using System.Text;
using AutoMapper;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Paperless.Api.Contracts;
using Paperless.Api.Controllers;
using Paperless.Api.Mapping;
using Paperless.Api.Messaging;
using Paperless.Contracts;
using Paperless.Business;
using Paperless.Dal;
using Paperless.Domain;

namespace Paperless.UnitTests;

public class DocumentPersistenceTests : IDisposable
{
    private readonly SqliteConnection connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=True");
    private readonly PaperlessDbContext db;
    private readonly DocumentsController controller;
    private readonly Mock<IDocumentSearch> search = new();
    private readonly Mock<IDocumentUploadPublisher> publisher = new();
    private readonly Mock<IDocumentObjectStorage> storage = new();

    public DocumentPersistenceTests()
    {
        // xUnit creates a fresh test instance and database for each test.
        connection.Open();
        DbContextOptions<PaperlessDbContext> options = new DbContextOptionsBuilder<PaperlessDbContext>()
            .UseSqlite(connection).Options;
        db = new PaperlessDbContext(options);
        db.Database.EnsureCreated();
        DocumentRepository repository = new DocumentRepository(db, NullLogger<DocumentRepository>.Instance);
        DocumentService service = new DocumentService(repository, TimeProvider.System, NullLogger<DocumentService>.Instance);
        MapperConfiguration mapping = new MapperConfiguration(
            configuration => configuration.AddProfile<MappingConfiguration>(), NullLoggerFactory.Instance);
        mapping.AssertConfigurationIsValid();
        controller = new DocumentsController(
            service, mapping.CreateMapper(), NullLogger<DocumentsController>.Instance,
            publisher.Object, storage.Object, search.Object);
    }

    [Fact]
    public async Task Create_SavesDocument_AndReturnsItsLocation()
    {
        CreateDocumentDto input = new CreateDocumentDto("Rechnung", "rechnung.pdf");

        ActionResult<DocumentDto> result = await controller.Create(input, CancellationToken.None);

        CreatedAtActionResult location = Assert.IsType<CreatedAtActionResult>(result.Result);
        DocumentDto response = Assert.IsType<DocumentDto>(location.Value);
        db.ChangeTracker.Clear();
        Document stored = Assert.Single(await db.Documents.ToListAsync());
        Assert.Equal(stored.Id, location.RouteValues!["id"]);
        Assert.Equal(stored.Id, response.Id);
        Assert.Equal(input.Title, stored.Title);
        Assert.Equal(input.FileName, stored.FileName);
    }

    [Fact]
    public async Task GetById_ReturnsStoredDocument()
    {
        Document document = await SeedDocumentAsync();

        ActionResult<DocumentDto> result = await controller.GetById(document.Id, CancellationToken.None);

        DocumentDto response = Assert.IsType<DocumentDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(document.Id, response.Id);
        Assert.Equal(document.FileName, response.FileName);
    }

    [Fact]
    public async Task GetById_ThrowsWhenDocumentDoesNotExist()
    {
        await Assert.ThrowsAsync<DocumentNotFoundException>(
            () => controller.GetById(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task GetAll_ListsStoredDocuments()
    {
        Document document = await SeedDocumentAsync();

        ActionResult<IReadOnlyList<DocumentDto>> result = await controller.GetAll(null, CancellationToken.None);

        var documents = Assert.IsAssignableFrom<IReadOnlyList<DocumentDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(document.Id, Assert.Single(documents).Id);
    }

    [Fact]
    public async Task Update_SavesMetadata_AndKeepsCreationTime()
    {
        Document document = await SeedDocumentAsync();
        UpdateDocumentDto input = new UpdateDocumentDto("Neue Rechnung", "neu.pdf");

        ActionResult<DocumentDto> result = await controller.Update(document.Id, input, CancellationToken.None);

        Assert.IsType<OkObjectResult>(result.Result);
        db.ChangeTracker.Clear();
        Document stored = Assert.Single(await db.Documents.ToListAsync());
        Assert.Equal(document.Id, stored.Id);
        Assert.Equal(document.CreatedAt, stored.CreatedAt);
        Assert.Equal(input.Title, stored.Title);
        Assert.Equal(input.FileName, stored.FileName);
    }

    [Fact]
    public async Task AddNote_SavesNoteForTheDocument()
    {
        Document document = await SeedDocumentAsync();
        CreateNoteDto input = new CreateNoteDto("Geprüft");

        ActionResult<DocumentNoteDto> result = await controller.AddNote(document.Id, input, CancellationToken.None);

        DocumentNoteDto response = Assert.IsType<DocumentNoteDto>(Assert.IsType<CreatedAtActionResult>(result.Result).Value);
        db.ChangeTracker.Clear();
        DocumentNote stored = Assert.Single(await db.Notes.ToListAsync());
        Assert.Equal(stored.Id, response.Id);
        Assert.Equal(document.Id, stored.DocumentId);
        Assert.Equal(input.Text, stored.Text);
    }

    [Fact]
    public async Task GetNotes_OnlyReturnsNotesForTheRequestedDocument()
    {
        Document document = await SeedDocumentAsync();
        Document otherDocument = await SeedDocumentAsync();
        DocumentNote note = await SeedNoteAsync(document.Id);
        await SeedNoteAsync(otherDocument.Id);

        ActionResult<IReadOnlyList<DocumentNoteDto>> result = await controller.GetNotes(document.Id, CancellationToken.None);

        var notes = Assert.IsAssignableFrom<IReadOnlyList<DocumentNoteDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(note.Id, Assert.Single(notes).Id);
    }

    [Fact]
    public async Task Delete_RemovesDocumentAndItsNotes()
    {
        Document document = await SeedDocumentAsync();
        await SeedNoteAsync(document.Id);

        IActionResult result = await controller.Delete(document.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        db.ChangeTracker.Clear();
        Assert.Empty(await db.Documents.ToListAsync());
        Assert.Empty(await db.Notes.ToListAsync());
    }

    [Fact]
    public async Task GetAll_DelegatesSearchToInjectedService()
    {
        Document match = new Document { Id = Guid.NewGuid(), Title = "Rechnung", FileName = "rechnung.pdf" };
        search.Setup(service => service.SearchAsync("Rechnung", CancellationToken.None))
            .ReturnsAsync(new[] { match });

        var result = await controller.GetAll(" Rechnung ", CancellationToken.None);

        var documents = Assert.IsAssignableFrom<IReadOnlyList<DocumentDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(match.Id, Assert.Single(documents).Id);
        search.Verify(service => service.SearchAsync("Rechnung", CancellationToken.None), Times.Once);
    }

    [Theory]
    [InlineData(OcrStatus.Done)]
    [InlineData(OcrStatus.NotRequested)]
    public async Task GetOcrText_ReturnsUtf8Attachment(OcrStatus status)
    {
        Document document = await SeedDocumentAsync(status);
        byte[] expected = Encoding.UTF8.GetBytes("Überweisung\nBetrag: € 32");
        storage.Setup(item => item.DownloadAsync(DocumentUploadJob.OcrKey(document.Id),
                It.IsAny<Stream>(), CancellationToken.None))
            .Returns((string key, Stream destination, CancellationToken ct) =>
                destination.WriteAsync(expected.AsMemory(), ct).AsTask());

        FileContentResult result = Assert.IsType<FileContentResult>(
            await controller.GetOcrText(document.Id, CancellationToken.None));

        Assert.Equal("text/plain; charset=utf-8", result.ContentType);
        Assert.Equal($"ocr-{document.Id:D}.txt", result.FileDownloadName);
        Assert.Equal(expected, result.FileContents);
    }

    [Fact]
    public async Task GetOcrText_ReturnsNotFoundIfObjectIsMissing()
    {
        Document document = await SeedDocumentAsync(OcrStatus.Done);
        string key = DocumentUploadJob.OcrKey(document.Id);
        storage.Setup(item => item.DownloadAsync(key, It.IsAny<Stream>(), CancellationToken.None))
            .ThrowsAsync(new DocumentObjectNotFoundException(key, new FileNotFoundException()));

        Assert.IsType<NotFoundObjectResult>(await controller.GetOcrText(document.Id, CancellationToken.None));
    }

    [Theory]
    [InlineData(OcrStatus.Pending)]
    [InlineData(OcrStatus.Failed)]
    public async Task GetOcrText_SkipsStorageIfOcrIsIncomplete(OcrStatus status)
    {
        Document document = await SeedDocumentAsync(status);
        Assert.IsType<NotFoundObjectResult>(await controller.GetOcrText(document.Id, CancellationToken.None));
        storage.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RetryOcr_QueuesFailedDocumentAndPreventsDuplicateRetry()
    {
        Document document = await SeedDocumentAsync(OcrStatus.Failed);
        publisher.Setup(item => item.PublishAsync(It.IsAny<DocumentUploadJob>(), CancellationToken.None))
            .Returns(Task.CompletedTask);

        var result = await controller.RetryOcr(document.Id, db, CancellationToken.None);
        var response = Assert.IsType<DocumentDto>(Assert.IsType<AcceptedAtActionResult>(result.Result).Value);
        Assert.Equal(OcrStatus.Pending, response.OcrStatus);
        db.ChangeTracker.Clear();
        Assert.Equal(OcrStatus.Pending, (await db.Documents.SingleAsync()).OcrStatus);

        result = await controller.RetryOcr(document.Id, db, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(result.Result);
        publisher.Verify(item => item.PublishAsync(
            It.Is<DocumentUploadJob>(job => job.DocumentId == document.Id && job.Version == 2
                && job.ObjectKey == DocumentUploadJob.PdfKey(document.Id)),
            CancellationToken.None), Times.Once);
    }

    [Fact]
    public async Task RetryOcr_LeavesFailedStatusIfPublishFails()
    {
        Document document = await SeedDocumentAsync(OcrStatus.Failed);
        publisher.Setup(item => item.PublishAsync(It.IsAny<DocumentUploadJob>(), CancellationToken.None))
            .ThrowsAsync(new DocumentUploadQueueUnavailableException(new IOException()));

        await Assert.ThrowsAsync<DocumentUploadQueueUnavailableException>(
            () => controller.RetryOcr(document.Id, db, CancellationToken.None));
        db.ChangeTracker.Clear();
        Assert.Equal(OcrStatus.Failed, (await db.Documents.SingleAsync()).OcrStatus);
    }

    private async Task<Document> SeedDocumentAsync(OcrStatus status = OcrStatus.NotRequested)
    {
        Document document = new Document
        {
            Id = Guid.NewGuid(),
            Title = "Rechnung",
            FileName = "rechnung.pdf",
            OcrStatus = status,
            CreatedAt = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero)
        };
        db.Documents.Add(document);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return document;
    }

    private async Task<DocumentNote> SeedNoteAsync(Guid documentId)
    {
        DocumentNote note = new DocumentNote
        {
            Id = Guid.NewGuid(),
            DocumentId = documentId,
            Text = "Geprüft",
            CreatedAt = new DateTimeOffset(2026, 10, 1, 12, 0, 0, TimeSpan.Zero)
        };
        db.Notes.Add(note);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return note;
    }

    public void Dispose()
    {
        db.Dispose();
        connection.Dispose();
    }
}
