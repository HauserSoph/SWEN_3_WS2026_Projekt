using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Paperless.Contracts;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using RabbitMQ.Client.Exceptions;

namespace Paperless.OcrWorker;

public sealed class UploadWorker(IOptions<RabbitMqOptions> options, ILogger<UploadWorker> logger) : BackgroundService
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
                consumer.ReceivedAsync += (_, delivery) => ProcessAsync(channel, delivery);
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

    private async Task ProcessAsync(IChannel channel, BasicDeliverEventArgs delivery)
    {
        DocumentUploadJob? job;
        try
        {
            job = JsonSerializer.Deserialize<DocumentUploadJob>(delivery.Body.Span);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "OCR worker: Rejected an invalid upload message.");
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, delivery.CancellationToken);
            return;
        }

        if (job is null || job.Version != 1 || job.DocumentId == Guid.Empty)
        {
            logger.LogWarning("OCR worker: Rejected an unsupported upload message.");
            await channel.BasicRejectAsync(delivery.DeliveryTag, requeue: false, delivery.CancellationToken);
            return;
        }

        logger.LogInformation("OCR worker: Received document {DocumentId} for OCR.", job.DocumentId);
        await channel.BasicAckAsync(delivery.DeliveryTag, multiple: false, delivery.CancellationToken);
    }
}
