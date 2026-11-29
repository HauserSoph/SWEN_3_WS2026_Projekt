namespace Paperless.Contracts;

public interface IDocumentObjectStorage
{
    Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken ct);
    Task DownloadAsync(string key, Stream destination, CancellationToken ct);
    Task RemoveAsync(string key, CancellationToken ct);
}
