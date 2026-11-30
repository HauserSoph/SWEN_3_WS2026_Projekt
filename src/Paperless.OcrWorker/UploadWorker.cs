using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Paperless.Dal;
using Paperless.Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Paperless.Contracts;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Paperless.OcrWorker;

public sealed class UploadWorker(
    IOptions<RabbitMqOptions> options,
    IServiceScopeFactory scopes,
    IDocumentObjectStorage objectStorage,
    PdfTextRecognizer recognizer,
    ElasticsearchTextIndex textIndex,
    ILogger<UploadWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        RabbitMqOptions settings = options.Value;
        ConnectionFactory factory = new ConnectionFactory
        {
            HostName = settings.Host,
            Port = settings.Port,
            UserName = settings.UserName,
            Password = settings.Password,
            AutomaticRecoveryEnabled = false
        };

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using IConnection connection = await factory.CreateConnectionAsync(ct);
                await using IChannel channel = await connection.CreateChannelAsync(cancellationToken: ct);
                await channel.QueueDeclareAsync(settings.Queue, durable: true, exclusive: false, autoDelete: false,
                    cancellationToken: ct);
                await channel.BasicQosAsync(0, 1, global: false, cancellationToken: ct);
                AsyncEventingBasicConsumer consumer = new(channel);
                TaskCompletionSource<Exception> consumerFailure = new(TaskCreationOptions.RunContinuationsAsynchronously);
                consumer.ReceivedAsync += async (_, delivery) =>
                {
                    try
                    {
                        await ProcessAsync(channel, delivery, ct);
                    }
                    catch (Exception exception) when (!ct.IsCancellationRequested)
                    {
                        consumerFailure.TrySetResult(exception);
                    }
                };
                await channel.BasicConsumeAsync(settings.Queue, autoAck: false, consumer, ct);
                logger.LogInformation("OCR worker: Listening on queue {Queue}.", settings.Queue);

                while (connection.IsOpen && channel.IsOpen)
                {
                    Task wait = Task.Delay(TimeSpan.FromSeconds(2), ct);
                    if (await Task.WhenAny(wait, consumerFailure.Task) == consumerFailure.Task)
                    {
                        logger.LogWarning(await consumerFailure.Task, "OCR worker could not settle a delivery. Reconnecting.");
                        break;
                    }
                }

                logger.LogWarning("OCR worker: Queue connection closed. Reconnecting.");
            }
            catch (Exception exception) when (exception is BrokerUnreachableException or OperationInterruptedException)
            {
                logger.LogWarning(exception, "OCR worker: Could not read queue {Queue}. Retrying.", settings.Queue);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    private async Task ProcessAsync(IChannel channel, BasicDeliverEventArgs delivery, CancellationToken stoppingToken)
    {
        using CancellationTokenSource cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(delivery.CancellationToken, stoppingToken);
        CancellationToken ct = cancellation.Token;
        DocumentUploadJob? job;
        try
        {
            job = JsonSerializer.Deserialize<DocumentUploadJob>(delivery.Body.Span);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "OCR worker: Rejected an invalid upload message.");
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, ct);
            return;
        }

        if (job is null || job.DocumentId == Guid.Empty || job.Version != 2
            || job.ObjectKey != DocumentUploadJob.PdfKey(job.DocumentId))
        {
            logger.LogWarning("OCR worker: Rejected an unsupported upload message.");
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, ct);
            return;
        }

        try
        {
            await ProcessDocumentAsync(job, delivery.Redelivered, ct);
        }
        catch (Exception exception) when (IsProcessingFailure(exception, ct))
        {
            bool retry = OcrRetryPolicy.ShouldRetry(exception, delivery.Redelivered);
            logger.LogWarning(exception, "OCR failed for document {DocumentId}. Retry: {Retry}.",
                job.DocumentId, retry);
            if (retry)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            else
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                PaperlessDbContext db = scope.ServiceProvider.GetRequiredService<PaperlessDbContext>();
                await db.Documents.Where(document => document.Id == job.DocumentId && document.OcrStatus != OcrStatus.Done)
                    .ExecuteUpdateAsync(update => update.SetProperty(document => document.OcrStatus, OcrStatus.Failed), ct);
            }

            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: retry, ct);
            return;
        }

        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
    }

    private async Task ProcessDocumentAsync(DocumentUploadJob job, bool redelivered, CancellationToken ct)
    {
        await using AsyncServiceScope scope = scopes.CreateAsyncScope();
        PaperlessDbContext db = scope.ServiceProvider.GetRequiredService<PaperlessDbContext>();
        if (!await db.Documents.AnyAsync(document => document.Id == job.DocumentId
            && document.OcrStatus != OcrStatus.Done, ct))
        {
            return;
        }

        string textKey = DocumentUploadJob.OcrKey(job.DocumentId);
        string? savedText = redelivered ? await ReadStoredTextAsync(textKey, ct) : null;
        string text = savedText ?? await RecognizeAsync(job.ObjectKey!, ct);

        // Hold the row lock while writing OCR output. A concurrent delete either wins
        // before this lock or queues its cleanup after these writes have finished.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        List<Document> documents = await db.Documents.FromSqlInterpolated($"""
            SELECT * FROM "Documents" WHERE "Id" = {job.DocumentId} FOR UPDATE
            """).ToListAsync(ct);
        Document? document = documents.SingleOrDefault();
        if (document is null || document.OcrStatus == OcrStatus.Done)
        {
            return;
        }

        using MemoryStream content = new(Encoding.UTF8.GetBytes(text));
        if (savedText is null)
        {
            await objectStorage.PutAsync(textKey, content, content.Length, "text/plain; charset=utf-8", ct);
        }
        await textIndex.InitializeAsync(ct);
        await textIndex.StoreAsync(job.DocumentId, text, ct);
        document.OcrStatus = OcrStatus.Done;
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation("OCR worker: Indexed OCR text for document {DocumentId}.", job.DocumentId);
    }

    private async Task<string> RecognizeAsync(string key, CancellationToken ct)
    {
        DirectoryInfo temporary = Directory.CreateTempSubdirectory("paperless-upload-");
        try
        {
            string pdfPath = Path.Combine(temporary.FullName, "document.pdf");
            await using (FileStream pdf = File.Create(pdfPath))
            {
                await objectStorage.DownloadAsync(key, pdf, ct);
            }

            return await recognizer.RecognizeAsync(pdfPath, ct);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private async Task<string?> ReadStoredTextAsync(string key, CancellationToken ct)
    {
        using MemoryStream content = new();
        try
        {
            await objectStorage.DownloadAsync(key, content, ct);
        }
        catch (DocumentObjectNotFoundException)
        {
            return null;
        }

        content.Position = 0;
        using StreamReader reader = new(content, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    private static bool IsProcessingFailure(Exception exception, CancellationToken ct) =>
        exception is OcrException or IOException or UnauthorizedAccessException or DocumentObjectNotFoundException
            or DocumentStorageUnavailableException or HttpRequestException or JsonException
            || exception is OperationCanceledException && !ct.IsCancellationRequested;
}
