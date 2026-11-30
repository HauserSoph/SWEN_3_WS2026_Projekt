using System.Net;
using Paperless.OcrWorker;

namespace Paperless.UnitTests;

public class OcrWorkerTests
{
    [Theory]
    [InlineData(400, false, false)]
    [InlineData(404, false, false)]
    [InlineData(429, false, true)]
    [InlineData(503, false, true)]
    [InlineData(503, true, false)]
    [InlineData(null, false, true)]
    [InlineData(null, true, false)]
    public void HttpFailuresHaveBoundedRetries(int? status, bool redelivered, bool expected)
    {
        HttpRequestException failure = new("Index request failed", null, (HttpStatusCode?)status);
        Assert.Equal(expected, OcrRetryPolicy.ShouldRetry(failure, redelivered));
    }

    [Fact]
    public void InvalidPdfIsRejectedOnFirstDelivery()
    {
        Assert.False(OcrRetryPolicy.ShouldRetry(new OcrException("Invalid PDF"), false));
    }

    [Fact]
    public async Task PdfRecognizerSortsPagesNumericallyAndCleansUp()
    {
        string? renderedDirectory = null;
        PdfTextRecognizer recognizer = new((executable, args, _) =>
        {
            if (executable == "pdftoppm")
            {
                string prefix = args[^1];
                renderedDirectory = Path.GetDirectoryName(prefix);
                File.WriteAllText(prefix + "-10.png", "");
                File.WriteAllText(prefix + "-2.png", "");
                return Task.FromResult("");
            }

            Assert.Equal("tesseract", executable);
            return Task.FromResult(" " + Path.GetFileNameWithoutExtension(args[0]) + "\n");
        });

        Assert.Equal("page-2\n\npage-10", await recognizer.RecognizeAsync("sample.pdf"));
        Assert.NotNull(renderedDirectory);
        Assert.False(Directory.Exists(renderedDirectory));
    }

    [Theory]
    [InlineData(200)]
    [InlineData(400)]
    public async Task TextIndexWritesOcrFieldAndPreservesHttpStatus(int status)
    {
        using IndexHandler handler = new((HttpStatusCode)status);
        using HttpClient client = new(handler) { BaseAddress = new Uri("http://elasticsearch:9200") };
        ElasticsearchTextIndex index = new(client);
        Guid id = Guid.NewGuid();

        Task store = index.StoreAsync(id, "Invoice", CancellationToken.None);
        if (status == 200)
        {
            await store;
        }
        else
        {
            HttpRequestException failure = await Assert.ThrowsAsync<HttpRequestException>(() => store);
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
        }

        Assert.Equal($"/paperless-document-metadata/_update/{id:D}?retry_on_conflict=3", handler.Path);
        Assert.Contains("\"ocrText\":\"Invoice\"", handler.Body);
        Assert.Contains("\"doc_as_upsert\":true", handler.Body);
    }

    private sealed class IndexHandler(HttpStatusCode status) : HttpMessageHandler
    {
        public string Path { get; private set; } = "";
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Path = request.RequestUri!.PathAndQuery;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status);
        }
    }
}
