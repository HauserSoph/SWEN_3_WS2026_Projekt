using System.Text;
using System.Text.Json;
using Minio.Exceptions;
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
    IOptions<StorageOptions> storageOptions,
    IDocumentObjectStorage objectStorage,
    PdfTextRecognizer recognizer,
    ElasticsearchTextIndex textIndex,
    ILogger<UploadWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        await IndexExistingTextAsync(ct);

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
                consumer.ReceivedAsync += (_, delivery) => ProcessAsync(channel, delivery, ct);
                await channel.BasicConsumeAsync(settings.Queue, autoAck: false, consumer, ct);
                logger.LogInformation("OCR worker: Listening on queue {Queue}.", settings.Queue);

                while (connection.IsOpen && channel.IsOpen)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), ct);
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

        if (job is null || job.DocumentId == Guid.Empty || !HasSupportedSource(job))
        {
            logger.LogWarning("OCR worker: Rejected an unsupported upload message.");
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, ct);
            return;
        }

        logger.LogInformation("OCR worker: Received document {DocumentId} for OCR.", job.DocumentId);
        string text;
        try
        {
            text = await GetOrRecognizeTextAsync(job, delivery.Redelivered, ct);
        }
        catch (Exception exception) when (exception is OcrException or IOException or UnauthorizedAccessException
            or MinioException or HttpRequestException or DocumentStorageUnavailableException
            || exception is OperationCanceledException && !ct.IsCancellationRequested)
        {
            bool retry = exception is not (OcrException or FileNotFoundException or ObjectNotFoundException)
                && !delivery.Redelivered;
            logger.LogWarning(exception, "OCR worker: Processing failed for document {DocumentId}. Retry: {Retry}.",
                job.DocumentId, retry);
            if (retry)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: retry, ct);
            return;
        }

        try
        {
            await textIndex.StoreAsync(job.DocumentId, text, ct);
        }
        catch (Exception exception) when (IsIndexFailure(exception, ct))
        {
            logger.LogWarning(exception, "OCR worker: Indexing failed for document {DocumentId}. Retrying.", job.DocumentId);
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: true, ct);
            return;
        }

        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, ct);
        logger.LogInformation("OCR worker: Indexed OCR text for document {DocumentId}.", job.DocumentId);
    }

    private static bool HasSupportedSource(DocumentUploadJob job)
    {
        if (job.Version == 2)
        {
            return job.ObjectKey == DocumentUploadJob.PdfKey(job.DocumentId);
        }

        // Version 1 used a shared directory. Only accept file names generated by the old uploader.
        string? name = Path.GetFileName(job.StagedFilePath);
        return job.Version == 1 && name is not null && name.EndsWith(".upload", StringComparison.Ordinal)
            && Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _);
    }

    private async Task<string> GetOrRecognizeTextAsync(DocumentUploadJob job, bool redelivered, CancellationToken ct)
    {
        string textKey = DocumentUploadJob.OcrKey(job.DocumentId);
        if (redelivered)
        {
            string? saved = await ReadStoredTextAsync(textKey, ct);
            if (saved is not null)
            {
                return saved;
            }
        }

        DirectoryInfo temporary = Directory.CreateTempSubdirectory("paperless-upload-");
        try
        {
            string key = DocumentUploadJob.PdfKey(job.DocumentId);
            string pdfPath = Path.Combine(temporary.FullName, "document.pdf");
            if (job.Version == 1)
            {
                string legacyPath = Path.Combine(storageOptions.Value.IncomingPath, Path.GetFileName(job.StagedFilePath!));
                await using FileStream original = File.OpenRead(legacyPath);
                await objectStorage.PutAsync(key, original, original.Length, "application/pdf", ct);
            }

            await using (FileStream pdf = File.Create(pdfPath))
            {
                await objectStorage.DownloadAsync(key, pdf, ct);
            }

            string text = await recognizer.RecognizeAsync(pdfPath, ct);
            using MemoryStream content = new(Encoding.UTF8.GetBytes(text));
            await objectStorage.PutAsync(textKey, content, content.Length, "text/plain; charset=utf-8", ct);
            return text;
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private async Task IndexExistingTextAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await textIndex.InitializeAsync(ct);
                await foreach (string key in objectStorage.ListKeysAsync("ocr/", ct))
                {
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(key), "N", out Guid id)
                        || key != DocumentUploadJob.OcrKey(id))
                    {
                        continue;
                    }

                    string? text = await ReadStoredTextAsync(key, ct);
                    if (text is not null)
                    {
                        await textIndex.StoreAsync(id, text, ct);
                    }
                }
                return;
            }
            catch (Exception exception) when (IsIndexFailure(exception, ct) || exception is MinioException)
            {
                logger.LogWarning(exception, "OCR worker: Could not index saved OCR text. Retrying.");
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }

    private async Task<string?> ReadStoredTextAsync(string key, CancellationToken ct)
    {
        using MemoryStream content = new();
        try
        {
            await objectStorage.DownloadAsync(key, content, ct);
        }
        catch (ObjectNotFoundException)
        {
            return null;
        }

        content.Position = 0;
        using StreamReader reader = new(content, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct);
    }

    private static bool IsIndexFailure(Exception exception, CancellationToken ct) =>
        exception is HttpRequestException or IOException or JsonException
            || exception is OperationCanceledException && !ct.IsCancellationRequested;
}
