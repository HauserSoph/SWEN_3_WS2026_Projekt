using Paperless.Dal;
using Paperless.Domain;

namespace Paperless.Api.Search;

public sealed class DocumentIndexWorker(IServiceScopeFactory scopes, ILogger<DocumentIndexWorker> logger)
    : BackgroundService
{
    public override async Task StartAsync(CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        // The repository initializes the document tables on a new database.
        scope.ServiceProvider.GetRequiredService<IDocumentRepository>();
        await scope.ServiceProvider.GetRequiredService<DocumentIndexQueue>().InitializeAsync(ct);
        await base.StartAsync(ct);
    }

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
                if (await queue.ProcessBatchAsync(index.ApplyChangesAsync, ct))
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
