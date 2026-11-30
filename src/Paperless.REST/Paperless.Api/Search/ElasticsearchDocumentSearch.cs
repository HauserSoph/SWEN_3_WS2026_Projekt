using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Paperless.Business;
using Paperless.Contracts;
using Paperless.Domain;

namespace Paperless.Api.Search;

public sealed class ElasticsearchDocumentSearch(HttpClient client, ILogger<ElasticsearchDocumentSearch>? logger = null) : IDocumentSearch
{
    private const string Index = DocumentSearchIndex.Name;

    public async Task<IReadOnlyList<Document>> SearchAsync(string query, CancellationToken ct)
    {
        try
        {
            var request = new
            {
                size = 100,
                _source = new[] { "title", "fileName", "createdAt", "ocrStatus" },
                query = new
                {
                    @bool = new
                    {
                        filter = new { exists = new { field = "createdAt" } },
                        must = new
                        {
                            multi_match = new
                            {
                                query,
                                fields = new[] { "title", "fileName", "fileNameWords", DocumentSearchIndex.OcrTextField },
                                fuzziness = "AUTO"
                            }
                        }
                    }
                }
            };
            using HttpResponseMessage response = await client.PostAsJsonAsync(
                $"{Index}/_search?ignore_unavailable=true", request, ct);
            response.EnsureSuccessStatusCode();
            using JsonDocument result = await ReadResponseAsync(response, ct);
            List<Document> matches = [];
            foreach (JsonElement hit in result.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray())
            {
                JsonElement source = hit.GetProperty("_source");
                matches.Add(new Document
                {
                    Id = hit.GetProperty("_id").GetGuid(),
                    Title = source.GetProperty("title").GetString()!,
                    FileName = source.GetProperty("fileName").GetString()!,
                    CreatedAt = source.GetProperty("createdAt").GetDateTimeOffset(),
                    OcrStatus = source.TryGetProperty("ocrStatus", out JsonElement status)
                        && Enum.TryParse(status.GetString(), out OcrStatus parsed) ? parsed : OcrStatus.NotRequested
                });
            }
            return matches;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
            || exception is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new DocumentSearchUnavailableException(exception);
        }
    }

    public async Task<IReadOnlyCollection<Guid>> ApplyChangesAsync(
        IReadOnlyList<Guid> ids, IReadOnlyDictionary<Guid, Document> documents, CancellationToken ct)
    {
        StringBuilder batch = new();
        foreach (Guid id in ids)
        {
            if (documents.TryGetValue(id, out Document? document))
            {
                batch.Append(JsonSerializer.Serialize(new { update = new { _id = id, retry_on_conflict = 3 } })).Append('\n');
                batch.Append(JsonSerializer.Serialize(new
                {
                    doc = new
                    {
                        title = document.Title,
                        fileName = document.FileName,
                        fileNameWords = document.FileName.Replace('.', ' ').Replace('_', ' ').Replace('-', ' '),
                        createdAt = document.CreatedAt,
                        ocrStatus = document.OcrStatus.ToString()
                    },
                    doc_as_upsert = true
                })).Append('\n');
            }
            else
            {
                batch.Append(JsonSerializer.Serialize(new { delete = new { _id = id } })).Append('\n');
            }
        }

        using StringContent content = new(batch.ToString(), Encoding.UTF8, "application/x-ndjson");
        using HttpResponseMessage response = await client.PostAsync($"{Index}/_bulk", content, ct);
        response.EnsureSuccessStatusCode();
        using JsonDocument result = await ReadResponseAsync(response, ct);
        JsonElement items = result.RootElement.GetProperty("items");
        if (items.GetArrayLength() != ids.Count)
        {
            throw new JsonException("Elasticsearch returned an unexpected number of bulk results.");
        }

        List<Guid> retry = [];
        for (int i = 0; i < ids.Count; i++)
        {
            JsonElement item = items[i];
            if (item.TryGetProperty("delete", out JsonElement deletion)
                && deletion.GetProperty("status").GetInt32() == (int)HttpStatusCode.NotFound)
            {
                continue;
            }

            JsonElement action = item.EnumerateObject().First().Value;
            int status = action.GetProperty("status").GetInt32();
            if (status < 200 || status >= 300)
            {
                if (status == 429 || status >= 500)
                {
                    retry.Add(ids[i]);
                    logger?.LogWarning("Elasticsearch temporarily rejected index change for {DocumentId} (HTTP {Status}).",
                        ids[i], status);
                    continue;
                }
                logger?.LogError("Elasticsearch rejected index change for {DocumentId} (HTTP {Status}): {Error}",
                    ids[i], status, action.GetRawText());
            }
        }
        return retry;
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }
}
