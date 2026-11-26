using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Paperless.Domain;

namespace Paperless.Dal;

public sealed class DocumentIndexQueue(PaperlessDbContext db)
{
    // Install on existing databases as well as on newly created schemas.
    // The trigger and the document change commit in the same PostgreSQL transaction.
    public async Task InitializeAsync(CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("""
            SELECT pg_advisory_xact_lock(70321001);
            CREATE TABLE IF NOT EXISTS paperless_document_index_queue (
                document_id uuid PRIMARY KEY,
                revision uuid NOT NULL DEFAULT gen_random_uuid()
            );
            CREATE OR REPLACE FUNCTION paperless_queue_document_index() RETURNS trigger AS $$
            BEGIN
                INSERT INTO paperless_document_index_queue (document_id)
                VALUES (CASE WHEN TG_OP = 'DELETE' THEN OLD."Id" ELSE NEW."Id" END)
                ON CONFLICT (document_id) DO UPDATE SET revision = EXCLUDED.revision;
                RETURN NULL;
            END;
            $$ LANGUAGE plpgsql;
            CREATE OR REPLACE TRIGGER paperless_document_index_changed
                AFTER INSERT OR UPDATE OR DELETE ON "Documents"
                FOR EACH ROW EXECUTE FUNCTION paperless_queue_document_index();
            INSERT INTO paperless_document_index_queue (document_id)
                SELECT "Id" FROM "Documents"
                ON CONFLICT (document_id) DO NOTHING;
            """, ct);
        await transaction.CommitAsync(ct);
    }

    public async Task<bool> ProcessBatchAsync(
        Func<IReadOnlyList<Guid>, IReadOnlyDictionary<Guid, Document>, CancellationToken, Task> apply,
        CancellationToken ct)
    {
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        // Serialize index batches across API instances without locking the rows writers need.
        bool ownsLock = await db.Database.SqlQueryRaw<bool>(
            """SELECT pg_try_advisory_xact_lock(70321002) AS "Value" """).SingleAsync(ct);
        if (!ownsLock)
        {
            return false;
        }

        List<PendingChange> changes = await db.Database.SqlQueryRaw<PendingChange>("""
            SELECT document_id AS "DocumentId", revision AS "Revision"
            FROM paperless_document_index_queue
            ORDER BY document_id
            LIMIT 100
            """).ToListAsync(ct);
        if (changes.Count == 0)
        {
            return false;
        }

        Guid[] ids = changes.Select(change => change.DocumentId).ToArray();
        Dictionary<Guid, Document> documents = await db.Documents.AsNoTracking()
            .Where(document => ids.Contains(document.Id))
            .ToDictionaryAsync(document => document.Id, ct);
        await apply(ids, documents, ct);
        // A newer revision stays queued even when it arrives during the Elasticsearch request.
        Guid[] revisions = changes.Select(change => change.Revision).ToArray();
        await db.Database.ExecuteSqlAsync($"""
            DELETE FROM paperless_document_index_queue AS pending
            USING unnest({ids}::uuid[], {revisions}::uuid[]) AS applied(document_id, revision)
            WHERE pending.document_id = applied.document_id AND pending.revision = applied.revision
            """, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private sealed class PendingChange
    {
        public Guid DocumentId { get; init; }
        public Guid Revision { get; init; }
    }
}
