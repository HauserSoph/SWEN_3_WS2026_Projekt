using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Paperless.Api.Search;
using Paperless.Business;
using Paperless.Domain;

namespace Paperless.UnitTests;

public class DocumentSearchTests
{
    [Fact]
    public async Task Search_IndexesExistingMetadata_AndReturnsStoredDocument()
    {
        Document document = new Document { Id = Guid.NewGuid(), Title = "Beleg", FileName = "Alte_Rechnung.pdf" };
        Mock<IDocumentService> documents = new Mock<IDocumentService>();
        documents.Setup(service => service.GetAllAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new[] { document });
        using SearchHandler handler = new SearchHandler(document.Id);
        using HttpClient client = new HttpClient(handler) { BaseAddress = new Uri("http://elasticsearch:9200") };
        ElasticsearchDocumentSearch search = new ElasticsearchDocumentSearch(
            client, documents.Object, NullLogger<ElasticsearchDocumentSearch>.Instance);

        IReadOnlyList<Document> results = await search.SearchAsync("RECHNUNG", CancellationToken.None);

        Assert.Same(document, Assert.Single(results));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("/paperless-documents/_bulk?refresh=wait_for", handler.Requests[0].Path);
        Assert.Contains("Alte Rechnung pdf", handler.Requests[0].Body);
        Assert.Equal("/paperless-documents/_search", handler.Requests[1].Path);
        Assert.Contains("RECHNUNG", handler.Requests[1].Body);
        Assert.Contains(document.Id.ToString(), handler.Requests[1].Body);
    }

    private sealed class SearchHandler(Guid documentId) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Requests { get; } = new List<(string Path, string Body)>();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string path = request.RequestUri!.PathAndQuery;
            Requests.Add((path, await request.Content!.ReadAsStringAsync(ct)));
            string body = Requests.Count == 1
                ? """{"errors":false}"""
                : $$$"""{"hits":{"hits":[{"_id":"{{{documentId}}}"}]}}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }
}
