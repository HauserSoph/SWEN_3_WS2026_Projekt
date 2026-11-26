using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Paperless.Business;
using Paperless.Domain;

namespace Paperless.Api.Search;

public sealed class ElasticsearchDocumentSearch(HttpClient client) : IDocumentSearch
{
    private const string Index = "paperless-document-metadata";

    public async Task<IReadOnlyList<Document>> SearchAsync(string query, CancellationToken ct)
    {
        try
        {
            var request = new
            {
                size = 100,
                query = new
                {
                    multi_match = new { query, fields = new[] { "title", "fileName", "fileNameWords" }, fuzziness = "AUTO" }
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
                    CreatedAt = source.GetProperty("createdAt").GetDateTimeOffset()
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

    public async Task ApplyChangesAsync(
        IReadOnlyList<Guid> ids, IReadOnlyDictionary<Guid, Document> documents, CancellationToken ct)
    {
        StringBuilder batch = new();
        foreach (Guid id in ids)
        {
            if (documents.TryGetValue(id, out Document? document))
            {
                batch.Append(JsonSerializer.Serialize(new { index = new { _id = id } })).Append('\n');
                batch.Append(JsonSerializer.Serialize(new
                {
                    title = document.Title,
                    fileName = document.FileName,
                    fileNameWords = document.FileName.Replace('.', ' ').Replace('_', ' ').Replace('-', ' '),
                    createdAt = document.CreatedAt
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
        foreach (JsonElement item in result.RootElement.GetProperty("items").EnumerateArray())
        {
            if (item.TryGetProperty("delete", out JsonElement deletion)
                && deletion.GetProperty("status").GetInt32() == (int)HttpStatusCode.NotFound)
            {
                continue;
            }

            JsonElement action = item.EnumerateObject().First().Value;
            int status = action.GetProperty("status").GetInt32();
            if (status < 200 || status >= 300)
            {
                throw new HttpRequestException($"Elasticsearch rejected a document index change with status {status}.");
            }
        }
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }
}
