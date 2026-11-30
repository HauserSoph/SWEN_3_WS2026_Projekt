using Microsoft.Extensions.DependencyInjection;
using Paperless.Dal;
using Paperless.Domain;

namespace Paperless.UnitTests;

public sealed class DocumentIndexQueueTests
{
    [PostgresFact]
    public async Task QueueDefersOnlyRetryableItemsAndPreservesNewerRevisions()
    {
        ServiceCollection services = new();
        services.AddLogging();
        DalAssembly.AddDatabase(services, Environment.GetEnvironmentVariable(PostgresFactAttribute.ConnectionVariable)!);
        services.AddScoped<DocumentIndexQueue>();
        await using ServiceProvider provider = services.BuildServiceProvider();
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        CancellationToken ct = CancellationToken.None;
        await DatabaseInitializer.InitializeAsync(scope.ServiceProvider, ct);

        PaperlessDbContext db = scope.ServiceProvider.GetRequiredService<PaperlessDbContext>();
        DocumentIndexQueue queue = scope.ServiceProvider.GetRequiredService<DocumentIndexQueue>();
        Document retry = new() { Id = Guid.NewGuid(), Title = "Retry", FileName = "retry.pdf", CreatedAt = DateTimeOffset.UtcNow };
        Document completed = new() { Id = Guid.NewGuid(), Title = "Complete", FileName = "complete.pdf", CreatedAt = DateTimeOffset.UtcNow };
        db.Documents.AddRange(retry, completed);
        await db.SaveChangesAsync(ct);

        Assert.True(await queue.ProcessBatchAsync((ids, documents, _) =>
        {
            Assert.Contains(retry.Id, ids);
            Assert.Contains(completed.Id, ids);
            Assert.Equal("Retry", documents[retry.Id].Title);
            return Task.FromResult<IReadOnlyCollection<Guid>>([retry.Id]);
        }, ct));

        await queue.InitializeAsync(ct);
        Assert.False(await queue.ProcessBatchAsync((_, _, _) => throw new InvalidOperationException("No work is due"), ct));

        retry.Title = "New revision";
        await db.SaveChangesAsync(ct);

        Assert.True(await queue.ProcessBatchAsync(async (ids, documents, token) =>
        {
            Assert.Equal(retry.Id, Assert.Single(ids));
            Assert.Equal("New revision", documents[retry.Id].Title);

            await using AsyncServiceScope writerScope = provider.CreateAsyncScope();
            PaperlessDbContext writer = writerScope.ServiceProvider.GetRequiredService<PaperlessDbContext>();
            writer.Documents.Remove(await writer.Documents.FindAsync([retry.Id], token)
                ?? throw new InvalidOperationException("Test document is missing"));
            await writer.SaveChangesAsync(token);
            return [];
        }, ct));

        Assert.True(await queue.ProcessBatchAsync((ids, documents, _) =>
        {
            Assert.Equal(retry.Id, Assert.Single(ids));
            Assert.Empty(documents);
            return Task.FromResult<IReadOnlyCollection<Guid>>([]);
        }, ct));

        Assert.False(await queue.ProcessBatchAsync((_, _, _) => throw new InvalidOperationException("Queue should be empty"), ct));
        db.Documents.Remove(completed);
        await db.SaveChangesAsync(ct);
        await queue.ProcessBatchAsync((_, _, _) => Task.FromResult<IReadOnlyCollection<Guid>>([]), ct);
    }
}

public sealed class PostgresFactAttribute : FactAttribute
{
    public const string ConnectionVariable = "PAPERLESS_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ConnectionVariable)))
        {
            Skip = $"Set {ConnectionVariable} to the connection string of an isolated PostgreSQL test database.";
        }
    }
}
