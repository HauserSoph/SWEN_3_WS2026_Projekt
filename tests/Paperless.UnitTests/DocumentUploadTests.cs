using AutoMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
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
    private readonly DirectoryInfo incoming = Directory.CreateTempSubdirectory();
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
        controller = new DocumentsController(
            service.Object, Mock.Of<IMapper>(), NullLogger<DocumentsController>.Instance, publisher.Object,
            Options.Create(new StorageOptions { IncomingPath = incoming.FullName }), Mock.Of<IDocumentSearch>());
        file = new FormFile(content, 0, content.Length, "file", document.FileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };
    }

    [Fact]
    public async Task Upload_PublishSucceeds_ReturnsAcceptedAndKeepsFile()
    {
        publisher.Setup(publisher => publisher.PublishAsync(
            It.IsAny<DocumentUploadJob>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        ActionResult<DocumentDto> response = await controller.Upload(document.Title, file, CancellationToken.None);

        Assert.IsType<AcceptedAtActionResult>(response.Result);
        Assert.Equal(content.Length, Assert.Single(incoming.GetFiles()).Length);
        publisher.Verify(publisher => publisher.PublishAsync(
            It.Is<DocumentUploadJob>(job => job.DocumentId == document.Id && File.Exists(job.StagedFilePath)),
            It.IsAny<CancellationToken>()), Times.Once);
        service.Verify(service => service.DeleteAsync(document.Id, CancellationToken.None), Times.Never);
    }

    [Fact]
    public async Task Upload_PublishFails_RemovesDocumentAndFile()
    {
        var failure = new DocumentUploadQueueUnavailableException(new IOException("RabbitMQ unavailable"));
        publisher.Setup(publisher => publisher.PublishAsync(
            It.Is<DocumentUploadJob>(job => job.DocumentId == document.Id && File.Exists(job.StagedFilePath)),
            It.IsAny<CancellationToken>())).ThrowsAsync(failure);

        var result = await Assert.ThrowsAsync<DocumentUploadQueueUnavailableException>(
            () => controller.Upload(document.Title, file, CancellationToken.None));

        Assert.Same(failure, result);
        Assert.Empty(incoming.GetFiles());
        service.Verify(service => service.DeleteAsync(document.Id, CancellationToken.None), Times.Once);
        publisher.Verify(publisher => publisher.PublishAsync(
            It.IsAny<DocumentUploadJob>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("text/plain", "%PDF", "content type")]
    [InlineData("application/pdf", "plain text", "signature")]
    [InlineData("application/pdf", "%PD", "signature")]
    public async Task Upload_RejectsInvalidPdfBeforeStaging(string contentType, string bytes, string expectedError)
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
        Assert.Empty(incoming.GetFiles());
        service.VerifyNoOtherCalls();
        publisher.VerifyNoOtherCalls();
    }

    public void Dispose()
    {
        content.Dispose();
        incoming.Delete(recursive: true);
    }
}
