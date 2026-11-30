using AutoMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Paperless.Api.Contracts;
using Paperless.Api.Controllers;
using Paperless.Api.Messaging;
using Paperless.Business;
using Paperless.Domain;
using Paperless.Contracts;

namespace Paperless.UnitTests;

public class DocumentUploadTests : IDisposable
{
    private readonly Mock<IDocumentObjectStorage> storage = new();
    private readonly Document document = new Document { Id = Guid.NewGuid(), Title = "Rechnung", FileName = "rechnung.pdf" };
    private readonly Mock<IDocumentService> service = new Mock<IDocumentService>();
    private readonly Mock<IDocumentUploadPublisher> publisher = new Mock<IDocumentUploadPublisher>();
    private readonly MemoryStream content = new MemoryStream("%PDF-test"u8.ToArray());
    private readonly DocumentsController controller;
    private readonly FormFile file;

    public DocumentUploadTests()
    {
        service.Setup(service => service.CreateAsync(
            It.Is<CreateDocumentCommand>(command => command.Title == document.Title && command.FileName == document.FileName),
            It.IsAny<CancellationToken>())).ReturnsAsync(document);
        service.Setup(service => service.DeleteAsync(document.Id, CancellationToken.None)).Returns(Task.CompletedTask);
        storage.Setup(storage => storage.PutAsync(DocumentUploadJob.PdfKey(document.Id), It.IsAny<Stream>(),
            It.IsAny<long>(), "application/pdf", It.IsAny<CancellationToken>()))
            .Callback<string, Stream, long, string, CancellationToken>((_, source, length, _, _) =>
            {
                using MemoryStream uploaded = new();
                source.CopyTo(uploaded);
                Assert.Equal("%PDF-test"u8.ToArray(), uploaded.ToArray());
                Assert.Equal(content.Length, length);
            })
            .Returns(Task.CompletedTask);
        controller = new DocumentsController(
            service.Object, Mock.Of<IMapper>(), NullLogger<DocumentsController>.Instance, publisher.Object,
            storage.Object, Mock.Of<IDocumentSearch>());
        file = new FormFile(content, 0, content.Length, "file", document.FileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  Rechnung November.pdf  ")]
    public async Task Upload_PublishSucceeds_ReturnsAcceptedAndKeepsObject(string? requestedFileName)
    {
        string expectedName = requestedFileName?.Trim() ?? file.FileName;
        document.FileName = expectedName;
        publisher.Setup(publisher => publisher.PublishAsync(
            It.IsAny<DocumentUploadJob>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        ActionResult<DocumentDto> response = await controller.Upload(document.Title, file, CancellationToken.None, requestedFileName);

        Assert.IsType<AcceptedAtActionResult>(response.Result);
        storage.Verify(storage => storage.PutAsync(DocumentUploadJob.PdfKey(document.Id), It.IsAny<Stream>(),
            content.Length, "application/pdf", It.IsAny<CancellationToken>()), Times.Once);
        storage.Verify(storage => storage.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        publisher.Verify(publisher => publisher.PublishAsync(
            It.Is<DocumentUploadJob>(job => job.DocumentId == document.Id && job.Version == 2
                && job.ObjectKey == DocumentUploadJob.PdfKey(document.Id)),
            It.IsAny<CancellationToken>()), Times.Once);
        service.Verify(service => service.CreateAsync(
            It.Is<CreateDocumentCommand>(command => command.FileName == expectedName),
            It.IsAny<CancellationToken>()), Times.Once);
        service.Verify(service => service.DeleteAsync(document.Id, CancellationToken.None), Times.Never);
    }

    [Fact]
    public async Task Upload_PublishFails_RemovesDocumentAndObject()
    {
        var failure = new DocumentUploadQueueUnavailableException(new IOException("RabbitMQ unavailable"));
        publisher.Setup(publisher => publisher.PublishAsync(
            It.Is<DocumentUploadJob>(job => job.DocumentId == document.Id && job.Version == 2
                && job.ObjectKey == DocumentUploadJob.PdfKey(document.Id)),
            It.IsAny<CancellationToken>())).ThrowsAsync(failure);

        var result = await Assert.ThrowsAsync<DocumentUploadQueueUnavailableException>(
            () => controller.Upload(document.Title, file, CancellationToken.None));

        Assert.Same(failure, result);
        storage.Verify(storage => storage.RemoveAsync(DocumentUploadJob.PdfKey(document.Id),
            It.IsAny<CancellationToken>()), Times.Once);
        service.Verify(service => service.DeleteAsync(document.Id, CancellationToken.None), Times.Once);
        publisher.Verify(publisher => publisher.PublishAsync(
            It.IsAny<DocumentUploadJob>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("text/plain", "%PDF", "content type")]
    [InlineData("application/pdf", "plain text", "signature")]
    [InlineData("application/pdf", "%PD", "signature")]
    public async Task Upload_RejectsInvalidPdfBeforeStorage(string contentType, string bytes, string expectedError)
    {
        using MemoryStream input = new(System.Text.Encoding.UTF8.GetBytes(bytes));
        FormFile invalid = new(input, 0, input.Length, "file", "rechnung.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };

        BusinessValidationException exception = await Assert.ThrowsAsync<BusinessValidationException>(
            () => controller.Upload(document.Title, invalid, CancellationToken.None));

        Assert.Contains(expectedError, exception.Message);
        storage.VerifyNoOtherCalls();
        service.VerifyNoOtherCalls();
        publisher.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        content.Dispose();
    }
}
