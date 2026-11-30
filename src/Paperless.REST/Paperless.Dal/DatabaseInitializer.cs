using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Paperless.Dal;

public static class DatabaseInitializer
{
    public static async Task InitializeAsync(IServiceProvider services, CancellationToken ct)
    {
        PaperlessDbContext db = services.GetRequiredService<PaperlessDbContext>();
        await using (IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct))
        {
            await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock(70321000)", ct);
            IRelationalDatabaseCreator creator = db.Database.GetService<IRelationalDatabaseCreator>();
            if (!await creator.HasTablesAsync(ct))
            {
                await creator.CreateTablesAsync(ct);
            }
            await db.Database.ExecuteSqlRawAsync("""
                ALTER TABLE "Documents" ADD COLUMN IF NOT EXISTS "OcrStatus" integer NOT NULL DEFAULT 0
                """, ct);
            await transaction.CommitAsync(ct);
        }

        await services.GetRequiredService<DocumentIndexQueue>().InitializeAsync(ct);
    }
}
