using Microsoft.Extensions.Logging.Abstractions;
using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Moq;
using Paperless.Api.Contracts;
using Paperless.Business;
using Paperless.Dal;
using Paperless.Domain;

namespace Paperless.UnitTests;

// NullLogger erfüllt die Logger-Abhängigkeit, ohne während der Tests Logs auszugeben.
public class BackendValidationTests
{
    [Theory]
    [InlineData(null, "file.pdf")]
    [InlineData("   ", "file.pdf")]
    [InlineData("Title", null)]
    [InlineData("Title", "   ")]
    public async Task Create_BlankFields_DoesNotSave(string? title, string? fileName)
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        CreateDocumentCommand command = new CreateDocumentCommand(title!, fileName!);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.CreateAsync(command));

        repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(201, 10)]
    [InlineData(10, 256)]
    public async Task Create_TooLongFields_DoesNotSave(int titleLength, int fileNameLength)
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        CreateDocumentCommand command = new CreateDocumentCommand(new string('t', titleLength), new string('f', fileNameLength));

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.CreateAsync(command));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_NullCommand_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.CreateAsync(null!));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Update_NullCommand_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.UpdateAsync(Guid.NewGuid(), null!));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddNote_NullCommand_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.AddNoteAsync(Guid.NewGuid(), null!));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetById_EmptyId_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.GetByIdAsync(Guid.Empty));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Delete_EmptyId_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.DeleteAsync(Guid.Empty));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task GetNotes_EmptyId_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.GetNotesAsync(Guid.Empty));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Update_EmptyId_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.UpdateAsync(Guid.Empty, new UpdateDocumentCommand("Title", "file.pdf")));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddNote_EmptyId_DoesNotCallRepository()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.AddNoteAsync(Guid.Empty, new CreateNoteCommand("Note")));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Update_InvalidFileName_KeepsExistingMetadata()
    {
        Document document = new Document { Id = Guid.NewGuid(), Title = "Original", FileName = "original.pdf" };
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        repository.Setup(r => r.GetByIdAsync(document.Id, It.IsAny<CancellationToken>())).ReturnsAsync(document);
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        UpdateDocumentCommand command = new UpdateDocumentCommand("New title", " ");

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.UpdateAsync(document.Id, command));

        Assert.Equal("Original", document.Title);
        Assert.Equal("original.pdf", document.FileName);
        repository.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public async Task AddNote_BlankText_DoesNotSave(string? text)
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        CreateNoteCommand command = new CreateNoteCommand(text!);

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.AddNoteAsync(Guid.NewGuid(), command));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task AddNote_TooLongText_DoesNotSave()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        CreateNoteCommand command = new CreateNoteCommand(new string('n', 2001));

        await Assert.ThrowsAsync<BusinessValidationException>(() => service.AddNoteAsync(Guid.NewGuid(), command));

        repository.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_MaximumLengths_TrimsAndSavesDocument()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        string title = new string('t', 200);
        string fileName = new string('f', 255);

        Document document = await service.CreateAsync(new CreateDocumentCommand(" " + title + " ", fileName));

        Assert.Equal(title, document.Title);
        Assert.Equal(fileName, document.FileName);
        repository.Verify(r => r.AddAsync(document, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_MaximumLengths_SavesDocument()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        Document document = new Document { Id = Guid.NewGuid(), Title = "Original", FileName = "original.pdf" };
        repository.Setup(r => r.GetByIdAsync(document.Id, It.IsAny<CancellationToken>())).ReturnsAsync(document);
        string title = new string('t', 200);
        string fileName = new string('f', 255);

        Document updated = await service.UpdateAsync(document.Id, new UpdateDocumentCommand(title, fileName));

        Assert.Equal(title, updated.Title);
        Assert.Equal(fileName, updated.FileName);
        repository.Verify(r => r.UpdateAsync(document, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AddNote_MaximumLength_TrimsAndSavesNote()
    {
        Mock<IDocumentRepository> repository = new Mock<IDocumentRepository>();
        DocumentService service = new DocumentService(repository.Object, TimeProvider.System, NullLogger<DocumentService>.Instance);
        Document document = new Document { Id = Guid.NewGuid(), Title = "Original", FileName = "original.pdf" };
        repository.Setup(r => r.GetByIdAsync(document.Id, It.IsAny<CancellationToken>())).ReturnsAsync(document);
        string text = new string('n', 2000);

        DocumentNote note = await service.AddNoteAsync(document.Id, new CreateNoteCommand(" " + text + " "));

        Assert.Equal(text, note.Text);
        repository.Verify(r => r.AddNoteAsync(note, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void CreateDocumentDto_RejectsInvalidText(int length)
    {
        string text = length == 0 ? " " : new string('x', length);
        CreateDocumentDto input = new CreateDocumentDto(text, "file.pdf");

        bool isValid = Validator.TryValidateObject(input, new ValidationContext(input), null, true);

        Assert.False(isValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(256)]
    public void UpdateDocumentDto_RejectsInvalidText(int length)
    {
        string text = length == 0 ? " " : new string('x', length);
        UpdateDocumentDto input = new UpdateDocumentDto("Title", text);

        bool isValid = Validator.TryValidateObject(input, new ValidationContext(input), null, true);

        Assert.False(isValid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2001)]
    public void CreateNoteDto_RejectsInvalidText(int length)
    {
        string text = length == 0 ? " " : new string('x', length);
        CreateNoteDto input = new CreateNoteDto(text);

        bool isValid = Validator.TryValidateObject(input, new ValidationContext(input), null, true);

        Assert.False(isValid);
    }

    [Fact]
    public void SaveChanges_RejectsInvalidDocumentBeforeConnecting()
    {
        using PaperlessDbContext db = CreateContext();
        db.Documents.Add(new Document { Id = Guid.NewGuid(), Title = " ", FileName = "file.pdf" });

        Assert.Throws<ValidationException>(() => db.SaveChanges());
    }

    [Fact]
    public async Task SaveChangesAsync_RejectsInvalidDocumentBeforeConnecting()
    {
        using PaperlessDbContext db = CreateContext();
        db.Documents.Add(new Document { Id = Guid.NewGuid(), Title = " ", FileName = "file.pdf" });

        await Assert.ThrowsAsync<ValidationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_RejectsInvalidModifiedDocument()
    {
        using PaperlessDbContext db = CreateContext();
        Document document = new Document() { Id = Guid.NewGuid(), Title = "Title", FileName = "file.pdf" };
        // Track this object as an existing document, then change its file name.
        db.Attach(document);
        document.FileName = new string('f', 256);

        await Assert.ThrowsAsync<ValidationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_RejectsNoteWithoutParentId()
    {
        using PaperlessDbContext db = CreateContext();
        db.Notes.Add(new DocumentNote { Id = Guid.NewGuid(), DocumentId = Guid.Empty, Text = "Note" });

        await Assert.ThrowsAsync<ValidationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public void DatabaseModel_UsesRequiredFieldsAndMatchingLengthLimits()
    {
        using PaperlessDbContext db = CreateContext();
        // Read the metadata EF uses to describe the document and note tables.
        IEntityType document = db.Model.FindEntityType(typeof(Document))!;
        IEntityType note = db.Model.FindEntityType(typeof(DocumentNote))!;

        Assert.Equal(200, document.FindProperty(nameof(Document.Title))!.GetMaxLength());
        Assert.Equal(255, document.FindProperty(nameof(Document.FileName))!.GetMaxLength());
        Assert.Equal(2000, note.FindProperty(nameof(DocumentNote.Text))!.GetMaxLength());
        Assert.False(document.FindProperty(nameof(Document.Title))!.IsNullable);
        Assert.False(document.FindProperty(nameof(Document.FileName))!.IsNullable);
        Assert.False(note.FindProperty(nameof(DocumentNote.Text))!.IsNullable);
    }

    // Configure a context for the DAL checks. These tests never execute database queries.
    private static PaperlessDbContext CreateContext()
    {
        DbContextOptions<PaperlessDbContext> options = new DbContextOptionsBuilder<PaperlessDbContext>()
            .UseNpgsql("Host=127.0.0.1;Database=validation;Username=test;Password=test")
            .Options;
        return new PaperlessDbContext(options);
    }
}
