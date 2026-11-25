using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Paperless.Api.Messaging;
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
                using IConnection connection = factory.CreateConnection();
                using IModel channel = connection.CreateModel();
                channel.QueueDeclare(settings.Queue, durable: true, exclusive: false, autoDelete: false);
                channel.BasicQos(0, 1, false);
                EventingBasicConsumer consumer = new EventingBasicConsumer(channel);
                consumer.Received += (_, delivery) => Process(channel, delivery);
                channel.BasicConsume(settings.Queue, autoAck: false, consumer);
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

    private void Process(IModel channel, BasicDeliverEventArgs delivery)
    {
        DocumentUploadJob? job;
        try
        {
            job = JsonSerializer.Deserialize<DocumentUploadJob>(delivery.Body.Span);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "OCR worker: Rejected an invalid upload message.");
            channel.BasicReject(delivery.DeliveryTag, requeue: false);
            return;
        }

        if (job is null || job.Version != 1 || job.DocumentId == Guid.Empty)
        {
            logger.LogWarning("OCR worker: Rejected an unsupported upload message.");
            channel.BasicReject(delivery.DeliveryTag, requeue: false);
            return;
        }

        logger.LogInformation("OCR worker: Received document {DocumentId} for OCR.", job.DocumentId);
        channel.BasicAck(delivery.DeliveryTag, multiple: false);
    }
}
