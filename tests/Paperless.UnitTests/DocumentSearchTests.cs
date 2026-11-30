using System.Net;
using Paperless.Api.Search;
using Paperless.Business;
using Paperless.Domain;

namespace Paperless.UnitTests;

public class DocumentSearchTests
{
    [Fact]
    public async Task Search_QueriesElasticsearchAndMapsMetadata()
    {
        Guid id = Guid.NewGuid();
        using SearchHandler handler = new SearchHandler(HttpStatusCode.OK, $$$"""
            {"hits":{"hits":[{"_id":"{{{id}}}","_source":{
                "title":"Beleg","fileName":"Alte_Rechnung.pdf","createdAt":"2026-10-01T12:00:00Z"
            }}]}}
            """);
        using HttpClient client = new(handler) { BaseAddress = new Uri("http://elasticsearch:9200") };
        ElasticsearchDocumentSearch search = new(client);

        Document result = Assert.Single(await search.SearchAsync("RECHNUNG", CancellationToken.None));

        Assert.Equal(id, result.Id);
        Assert.Equal("Alte_Rechnung.pdf", result.FileName);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero), result.CreatedAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("/paperless-document-metadata/_search?ignore_unavailable=true", request.Path);
        Assert.Contains("RECHNUNG", request.Body);
        Assert.Contains("\"ocrText\"", request.Body);
        Assert.Contains("\"exists\":{\"field\":\"createdAt\"}", request.Body);
    }

    [Fact]
    public async Task Search_ReportsElasticsearchFailure()
    {
        using SearchHandler handler = new SearchHandler(HttpStatusCode.ServiceUnavailable, "");
        using HttpClient client = new(handler) { BaseAddress = new Uri("http://elasticsearch:9200") };
        ElasticsearchDocumentSearch search = new(client);

        await Assert.ThrowsAsync<DocumentSearchUnavailableException>(
            () => search.SearchAsync("Rechnung", CancellationToken.None));
    }

    [Fact]
    public async Task ApplyChanges_IndexesMetadataAndDeletesMissingDocuments()
    {
        Guid current = Guid.NewGuid();
        Guid deleted = Guid.NewGuid();
        using SearchHandler handler = new SearchHandler(HttpStatusCode.OK,
            """{"items":[{"update":{"status":201}},{"delete":{"status":404}}]}""");
        using HttpClient client = new(handler) { BaseAddress = new Uri("http://elasticsearch:9200") };
        ElasticsearchDocumentSearch search = new(client);
        Dictionary<Guid, Document> documents = new()
        {
            [current] = new Document { Id = current, Title = "Beleg", FileName = "Alte_Rechnung.pdf" }
        };

        await search.ApplyChangesAsync([current, deleted], documents, CancellationToken.None);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/paperless-document-metadata/_bulk", request.Path);
        string[] lines = request.Body.Split('\n');
        Assert.Contains($$$"""{"update":{"_id":"{{{current}}}","retry_on_conflict":3}}""", lines);
        Assert.Contains($$$"""{"delete":{"_id":"{{{deleted}}}"}}""", lines);
        Assert.Contains("Alte Rechnung pdf", request.Body);
        Assert.Contains("\"doc_as_upsert\":true", request.Body);
        Assert.DoesNotContain("\"ocrText\"", request.Body);
        Assert.Empty(lines[^1]);
    }

    [Theory]
    [InlineData(400, false)]
    [InlineData(429, true)]
    [InlineData(503, true)]
    public async Task ApplyChanges_OnlyRetriesTransientItemErrors(int status, bool retry)
    {
        Guid id = Guid.NewGuid();
        using SearchHandler handler = new(HttpStatusCode.OK, $$$"""
            {"items":[{"update":{"status":{{{status}}},"_id":"{{{id}}}"}},{"delete":{"status":404}}]}
            """);
        using HttpClient client = new(handler) { BaseAddress = new Uri("http://elasticsearch:9200") };
        ElasticsearchDocumentSearch search = new(client);
        IReadOnlyCollection<Guid> pending = await search.ApplyChangesAsync([id, Guid.NewGuid()],
            new Dictionary<Guid, Document> { [id] = new() { Id = id } }, CancellationToken.None);

        Assert.Equal(retry ? new[] { id } : Array.Empty<Guid>(), pending);
    }

    private sealed class SearchHandler(HttpStatusCode statusCode, string body) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.PathAndQuery, await request.Content!.ReadAsStringAsync(ct)));
            return new HttpResponseMessage(statusCode) { Content = new StringContent(body) };
        }
    }
}
