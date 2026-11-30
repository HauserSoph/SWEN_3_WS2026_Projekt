using System.Text.Json;
using Microsoft.Extensions.Options;
using Paperless.Contracts;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace Paperless.Api.Messaging;

public sealed class RabbitMqDocumentUploadPublisher(IOptions<RabbitMqOptions> options, IConnectionFactory factory)
    : IDocumentUploadPublisher, IAsyncDisposable
{
    private readonly RabbitMqOptions options = options.Value;
    private readonly SemaphoreSlim connectionLock = new(1);
    private IConnection? connection;

    public async Task PublishAsync(DocumentUploadJob job, CancellationToken cancellationToken = default)
    {
        try
        {
            await PublishToQueueAsync(job, cancellationToken);
        }
        catch (Exception exception) when (exception is BrokerUnreachableException or OperationInterruptedException
            or PublishException or IOException or TimeoutException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new DocumentUploadQueueUnavailableException(exception);
        }
    }

    private async Task PublishToQueueAsync(DocumentUploadJob job, CancellationToken cancellationToken)
    {
        IConnection current = await GetConnectionAsync(cancellationToken);
        var channelOptions = new CreateChannelOptions(
            publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true);
        await using IChannel channel = await current.CreateChannelAsync(channelOptions, cancellationToken);
        await channel.QueueDeclareAsync(options.Queue, durable: true, exclusive: false, autoDelete: false,
            cancellationToken: cancellationToken);

        byte[] body = JsonSerializer.SerializeToUtf8Bytes(job);
        BasicProperties properties = new() { Persistent = true };
        using CancellationTokenSource confirmation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        confirmation.CancelAfter(TimeSpan.FromSeconds(5));
        await channel.BasicPublishAsync(string.Empty, options.Queue, mandatory: true, properties, body,
            confirmation.Token);
    }

    private async Task<IConnection> GetConnectionAsync(CancellationToken ct)
    {
        await connectionLock.WaitAsync(ct);
        try
        {
            if (connection is { IsOpen: true })
            {
                return connection;
            }

            if (connection is not null)
            {
                await connection.DisposeAsync();
                connection = null;
            }

            connection = await factory.CreateConnectionAsync(ct);
            return connection;
        }
        finally
        {
            connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection is not null)
        {
            await connection.DisposeAsync();
        }
        connectionLock.Dispose();
    }
}
