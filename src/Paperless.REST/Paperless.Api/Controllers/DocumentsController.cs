using Microsoft.Extensions.Logging;
using AutoMapper;
using Microsoft.AspNetCore.Mvc;
using Paperless.Api.Contracts;
using Paperless.Api.Messaging;
using Paperless.Contracts;
using System.Net.Http.Headers;
using Paperless.Business;
using Paperless.Domain;
using Paperless.Dal;
using Microsoft.EntityFrameworkCore;

namespace Paperless.Api.Controllers;
// ApiController prüft die DTO-Attribute vor dem Methodenaufruf und liefert bei Fehlern 400.
// Der Controller kümmert sich um HTTP und Mapping; die Regeln stehen im Service.
[ApiController]
[Route("api/documents")]
public class DocumentsController : ControllerBase
{
    // Der eingebaute Logger wird durch Dependency Injection übergeben.
    private readonly ILogger<DocumentsController> logger;

    private readonly IDocumentService service;
    private readonly IMapper mapper;
    private readonly IDocumentUploadPublisher uploadPublisher;
    private readonly IDocumentObjectStorage objectStorage;
    private readonly IDocumentSearch documentSearch;
    public DocumentsController(IDocumentService service, IMapper mapper, ILogger<DocumentsController> logger,
        IDocumentUploadPublisher uploadPublisher, IDocumentObjectStorage objectStorage, IDocumentSearch documentSearch)
    {
        this.logger = logger;
        this.service = service;
        this.mapper = mapper;
        this.uploadPublisher = uploadPublisher;
        this.objectStorage = objectStorage;
        this.documentSearch = documentSearch;
    }
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<DocumentDto>>> GetAll(
        [FromQuery] string? search, CancellationToken ct)
    {
        logger.LogInformation("API: GET /api/documents");
        IReadOnlyList<Document> documents = string.IsNullOrWhiteSpace(search)
            ? await service.GetAllAsync(ct)
            : await documentSearch.SearchAsync(search.Trim(), ct);
        List<DocumentDto> response = new List<DocumentDto>();
        foreach (Document document in documents)
        {
            DocumentDto dto = mapper.Map<DocumentDto>(document);
            response.Add(dto);
        }
        return Ok(response);
    }
    [HttpGet("{id:guid}")]
    public async Task<ActionResult<DocumentDto>> GetById(Guid id, CancellationToken ct)
    {
        logger.LogInformation("API: GET /api/documents/{DocumentId}", id);
        Document document = await service.GetByIdAsync(id, ct);
        DocumentDto response = mapper.Map<DocumentDto>(document);
        return Ok(response);
    }
    [HttpPost]
    [Consumes("application/json")]
    public async Task<ActionResult<DocumentDto>> Create(CreateDocumentDto dto, CancellationToken ct)
    {
        logger.LogInformation("API: POST /api/documents");
        CreateDocumentCommand command = mapper.Map<CreateDocumentCommand>(dto);
        Document document = await service.CreateAsync(command, ct);
        DocumentDto response = mapper.Map<DocumentDto>(document);
        RouteValueDictionary routeValues = new RouteValueDictionary();
        routeValues.Add("id", document.Id);
        // 201 bedeutet erstellt. Der Location-Header verweist auf die URL des neuen Dokuments.
        return CreatedAtAction(nameof(GetById), routeValues, response);
    }

    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(50 * 1024 * 1024)]
    public async Task<ActionResult<DocumentDto>> Upload([FromForm] string? title, [FromForm] IFormFile file, CancellationToken ct, [FromForm(Name = "fileName")] string? requestedFileName = null)
    {
        logger.LogInformation("API: POST /api/documents (file upload)");
        if (file == null || file.Length == 0)
        {
            throw new BusinessValidationException("A non-empty file is required.");
        }
        const string pdfContentType = "application/pdf";
        if (!MediaTypeHeaderValue.TryParse(file.ContentType, out MediaTypeHeaderValue? mediaType)
            || !string.Equals(mediaType.MediaType, pdfContentType, StringComparison.OrdinalIgnoreCase))
        {
            throw new BusinessValidationException("The file must have content type application/pdf.");
        }

        await using Stream source = file.OpenReadStream();
        byte[] signature = new byte[4];
        if (await source.ReadAtLeastAsync(signature, signature.Length, false, ct) != signature.Length
            || !signature.AsSpan().SequenceEqual("%PDF"u8))
        {
            throw new BusinessValidationException("The file must start with a PDF signature.");
        }

        string originalName = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
        string fileName = string.IsNullOrWhiteSpace(requestedFileName) ? originalName : requestedFileName.Trim();
        if (fileName.Length is 0 or > 255)
        {
            throw new BusinessValidationException("File name must contain between 1 and 255 characters.");
        }

        source.Position = 0;
        Document document = await service.CreateAsync(new CreateDocumentCommand(title ?? string.Empty, fileName) { OcrStatus = OcrStatus.Pending }, ct);
        string objectKey = DocumentUploadJob.PdfKey(document.Id);
        try
        {
            await objectStorage.PutAsync(objectKey, source, file.Length, pdfContentType, ct);
            DocumentUploadJob job = new DocumentUploadJob(
                2, document.Id, fileName, pdfContentType, file.Length, ObjectKey: objectKey);
            await uploadPublisher.PublishAsync(job, ct);
            logger.LogInformation("API: Queued upload for document {DocumentId}.", document.Id);
        }
        catch
        {
            try
            {
                await service.DeleteAsync(document.Id, CancellationToken.None);
            }
            catch (Exception cleanupException)
            {
                logger.LogError(cleanupException, "API: Could not clean up failed upload for document {DocumentId}.", document.Id);
            }

            try
            {
                using CancellationTokenSource cleanupTimeout = new(TimeSpan.FromSeconds(10));
                await objectStorage.RemoveAsync(objectKey, cleanupTimeout.Token);
            }
            catch (Exception cleanupException)
            {
                logger.LogError(cleanupException, "API: Could not remove failed upload {ObjectKey}.", objectKey);
            }
            throw;
        }
        DocumentDto response = mapper.Map<DocumentDto>(document);
        RouteValueDictionary routeValues = new RouteValueDictionary { ["id"] = document.Id };
        return AcceptedAtAction(nameof(GetById), routeValues, response);
    }
    [HttpGet("{id:guid}/ocr/text")]
    public async Task<IActionResult> GetOcrText(Guid id, CancellationToken ct)
    {
        Document document = await service.GetByIdAsync(id, ct);
        if (document.OcrStatus is OcrStatus.Pending or OcrStatus.Failed)
        {
            return NotFound(new ProblemDetails { Title = "OCR text is unavailable." });
        }

        using MemoryStream text = new();
        try
        {
            await objectStorage.DownloadAsync(DocumentUploadJob.OcrKey(id), text, ct);
        }
        catch (DocumentObjectNotFoundException)
        {
            return NotFound(new ProblemDetails { Title = "OCR text is unavailable." });
        }

        return File(text.ToArray(), "text/plain; charset=utf-8", $"ocr-{id:D}.txt");
    }

    [HttpPost("{id:guid}/ocr/retry")]
    public async Task<ActionResult<DocumentDto>> RetryOcr(Guid id, [FromServices] PaperlessDbContext db, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        Document document = await service.GetByIdAsync(id, ct);
        int updated = await db.Documents.Where(item => item.Id == id && item.OcrStatus == OcrStatus.Failed)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.OcrStatus, OcrStatus.Pending), ct);
        if (updated == 0)
        {
            return Conflict(new ProblemDetails { Detail = "Only failed OCR can be retried." });
        }

        await uploadPublisher.PublishAsync(new DocumentUploadJob(
            2, id, document.FileName, "application/pdf", 0, DocumentUploadJob.PdfKey(id)), ct);
        await transaction.CommitAsync(ct);
        document.OcrStatus = OcrStatus.Pending;
        return AcceptedAtAction(nameof(GetById), new { id }, mapper.Map<DocumentDto>(document));
    }

    [HttpPut("{id:guid}")]
    public async Task<ActionResult<DocumentDto>> Update(Guid id, UpdateDocumentDto dto, CancellationToken ct)
    {
        logger.LogInformation("API: PUT /api/documents/{DocumentId}", id);
        UpdateDocumentCommand command = mapper.Map<UpdateDocumentCommand>(dto);
        Document document = await service.UpdateAsync(id, command, ct);
        DocumentDto response = mapper.Map<DocumentDto>(document);
        return Ok(response);
    }
    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct)
    {
        logger.LogInformation("API: DELETE /api/documents/{DocumentId}", id);
        await service.DeleteAsync(id, ct);
        return NoContent();
    }
    [HttpGet("{id:guid}/notes")]
    public async Task<ActionResult<IReadOnlyList<DocumentNoteDto>>> GetNotes(Guid id, CancellationToken ct)
    {
        logger.LogInformation("API: GET /api/documents/{DocumentId}/notes", id);
        IReadOnlyList<DocumentNote> notes = await service.GetNotesAsync(id, ct);
        List<DocumentNoteDto> response = new List<DocumentNoteDto>();
        foreach (DocumentNote note in notes)
        {
            DocumentNoteDto dto = mapper.Map<DocumentNoteDto>(note);
            response.Add(dto);
        }
        return Ok(response);
    }
    [HttpPost("{id:guid}/notes")]
    public async Task<ActionResult<DocumentNoteDto>> AddNote(Guid id, CreateNoteDto dto, CancellationToken ct)
    {
        logger.LogInformation("API: POST /api/documents/{DocumentId}/notes", id);
        CreateNoteCommand command = mapper.Map<CreateNoteCommand>(dto);
        DocumentNote note = await service.AddNoteAsync(id, command, ct);
        DocumentNoteDto response = mapper.Map<DocumentNoteDto>(note);
        RouteValueDictionary routeValues = new RouteValueDictionary();
        routeValues.Add("id", id);
        return CreatedAtAction(nameof(GetNotes), routeValues, response);
    }
}
