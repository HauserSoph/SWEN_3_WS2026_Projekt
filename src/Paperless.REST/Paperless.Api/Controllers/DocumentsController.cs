using Microsoft.Extensions.Logging;
using AutoMapper;
using Microsoft.AspNetCore.Mvc;
using Paperless.Api.Contracts;
using Paperless.Api.Messaging;
using Paperless.Contracts;
using System.Net.Http.Headers;
using Paperless.Business;
using Paperless.Domain;
using Microsoft.Extensions.Options;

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
    private readonly StorageOptions storageOptions;
    private readonly IDocumentSearch documentSearch;
    public DocumentsController(IDocumentService service, IMapper mapper, ILogger<DocumentsController> logger,
        IDocumentUploadPublisher uploadPublisher, IOptions<StorageOptions> storageOptions, IDocumentSearch documentSearch)
    {
        this.logger = logger;
        this.service = service;
        this.mapper = mapper;
        this.uploadPublisher = uploadPublisher;
        this.storageOptions = storageOptions.Value;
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
    public async Task<ActionResult<DocumentDto>> Upload([FromForm] string? title, [FromForm] IFormFile file, CancellationToken ct)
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

        string fileName = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
        if (fileName.Length is 0 or > 255)
        {
            throw new BusinessValidationException("File name must contain between 1 and 255 characters.");
        }

        string incomingPath = Path.GetFullPath(storageOptions.IncomingPath);
        Directory.CreateDirectory(incomingPath);
        string stagedFilePath = Path.Combine(incomingPath, $"{Guid.NewGuid():N}.upload");
        Document? document = null;
        try
        {
            await using (FileStream stream = System.IO.File.Create(stagedFilePath))
            {
                await stream.WriteAsync(signature, ct);
                await source.CopyToAsync(stream, ct);
            }

            document = await service.CreateAsync(
                new CreateDocumentCommand(title, fileName), ct);
            DocumentUploadJob job = new DocumentUploadJob(
                1, document.Id, fileName, pdfContentType, file.Length, stagedFilePath);
            await uploadPublisher.PublishAsync(job, ct);
            logger.LogInformation("API: Queued upload for document {DocumentId}.", document.Id);
        }
        catch
        {
            try
            {
                if (document is not null)
                {
                    await service.DeleteAsync(document.Id, CancellationToken.None);
                }
                System.IO.File.Delete(stagedFilePath);
            }
            catch (Exception cleanupException)
            {
                logger.LogError(cleanupException, "API: Could not clean up failed upload for document {DocumentId}.", document?.Id);
            }
            throw;
        }
        DocumentDto response = mapper.Map<DocumentDto>(document);
        RouteValueDictionary routeValues = new RouteValueDictionary { ["id"] = document.Id };
        return AcceptedAtAction(nameof(GetById), routeValues, response);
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
