using Paperless.Domain;

namespace Paperless.Business;

public interface IDocumentSearch
{
    Task<IReadOnlyList<Document>> SearchAsync(string query, CancellationToken ct);
}

public sealed class DocumentSearchUnavailableException(Exception innerException)
    : Exception("Document search is temporarily unavailable.", innerException);
