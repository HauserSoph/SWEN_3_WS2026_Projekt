using System.Text;
using System.Text.Json;
using Paperless.Business;
using Paperless.Domain;

namespace Paperless.Api.Search;

public sealed class ElasticsearchDocumentSearch(
    HttpClient client, IDocumentService documents, ILogger<ElasticsearchDocumentSearch> logger)
{
    private const string Index = "paperless-documents";
    private static readonly SemaphoreSlim SearchLock = new SemaphoreSlim(1);

    public async Task<IReadOnlyList<Document>> SearchAsync(string query, CancellationToken ct)
    {
        await SearchLock.WaitAsync(ct);
        try
        {
            return await SearchCurrentDocumentsAsync(query, ct);
        }
        finally
        {
            SearchLock.Release();
        }
    }

    private async Task<IReadOnlyList<Document>> SearchCurrentDocumentsAsync(string query, CancellationToken ct)
    {
        // PostgreSQL liefert auch Dokumente, die vor Einführung der Suche gespeichert wurden.
        IReadOnlyList<Document> current = await documents.GetAllAsync(ct);
        if (current.Count == 0)
        {
            return [];
        }

        Dictionary<Guid, Document> byId = current.ToDictionary(document => document.Id);
        StringBuilder batch = new StringBuilder();
        foreach (Document document in current)
        {
            batch.Append(JsonSerializer.Serialize(new { index = new { _id = document.Id } })).Append('\n');
            string fileNameWords = document.FileName.Replace('.', ' ').Replace('_', ' ').Replace('-', ' ');
            batch.Append(JsonSerializer.Serialize(new { title = document.Title, fileName = $"{document.FileName} {fileNameWords}" })).Append('\n');
        }

        using StringContent bulk = new StringContent(batch.ToString(), Encoding.UTF8, "application/x-ndjson");
        using HttpResponseMessage indexing = await client.PostAsync($"{Index}/_bulk?refresh=wait_for", bulk, ct);
        indexing.EnsureSuccessStatusCode();
        using JsonDocument indexResult = await ReadResponseAsync(indexing, ct);
        if (indexResult.RootElement.GetProperty("errors").GetBoolean())
        {
            throw new HttpRequestException("Elasticsearch could not index all document metadata.");
        }

        // Der Standard-Analyzer von Elasticsearch normalisiert Groß- und Kleinschreibung.
        var request = new
        {
            size = 100,
            _source = false,
            query = new
            {
                @bool = new
                {
                    filter = new { ids = new { values = byId.Keys } },
                    must = new { multi_match = new { query, fields = new[] { "title", "fileName" }, fuzziness = "AUTO" } }
                }
            }
        };
        using HttpResponseMessage search = await client.PostAsJsonAsync($"{Index}/_search", request, ct);
        search.EnsureSuccessStatusCode();
        using JsonDocument result = await ReadResponseAsync(search, ct);
        List<Document> matches = new List<Document>();
        foreach (JsonElement hit in result.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray())
        {
            Guid id = hit.GetProperty("_id").GetGuid();
            matches.Add(byId[id]);
        }
        logger.LogInformation("Elasticsearch: Found {DocumentCount} matching documents.", matches.Count);
        return matches;
    }

    private static async Task<JsonDocument> ReadResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }
}
