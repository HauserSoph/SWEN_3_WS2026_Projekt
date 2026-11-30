using Paperless.Dal;
using Paperless.Contracts;

namespace Paperless.Api.Search;

public sealed class DocumentIndexWorker(IServiceScopeFactory scopes, ILogger<DocumentIndexWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TimeSpan delay = TimeSpan.FromSeconds(1);
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                DocumentIndexQueue queue = scope.ServiceProvider.GetRequiredService<DocumentIndexQueue>();
                ElasticsearchDocumentSearch index = scope.ServiceProvider.GetRequiredService<ElasticsearchDocumentSearch>();
                IDocumentObjectStorage storage = scope.ServiceProvider.GetRequiredService<IDocumentObjectStorage>();
                if (await queue.ProcessBatchAsync(async (ids, documents, token) =>
                {
                    List<Guid> retry = [];
                    foreach (Guid id in ids.Where(id => !documents.ContainsKey(id)))
                    {
                        try
                        {
                            await storage.RemoveAsync(DocumentUploadJob.PdfKey(id), token);
                            await storage.RemoveAsync(DocumentUploadJob.OcrKey(id), token);
                        }
                        catch (DocumentStorageUnavailableException exception)
                        {
                            logger.LogWarning(exception, "Could not remove stored files for document {DocumentId}.", id);
                            retry.Add(id);
                        }
                    }
                    retry.AddRange(await index.ApplyChangesAsync(ids, documents, token));
                    return retry;
                }, ct))
                {
                    continue;
                }
            }
            catch (Exception exception) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Could not update the search index. Pending changes will be retried.");
                delay = TimeSpan.FromSeconds(5);
            }

            await Task.Delay(delay, ct);
        }
    }
}
