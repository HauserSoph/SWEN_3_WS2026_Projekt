using System.Text.Json;
using Microsoft.Extensions.Options;
using Moq;
using Paperless.Api.Messaging;
using Paperless.Contracts;
using RabbitMQ.Client;

namespace Paperless.UnitTests;

public sealed class DocumentUploadPublisherTests
{
    private readonly RabbitMqOptions settings = new();
    private readonly Mock<IConnectionFactory> factory = new();
    private readonly Mock<IConnection> connection = new();
    private readonly Mock<IChannel> channel = new();
    private readonly DocumentUploadJob job = new(2, Guid.NewGuid(), "sample.pdf", "application/pdf", 100, "originals/sample.pdf");

    [Fact]
    public async Task Publish_ReusesOpenConnectionAndReplacesClosedConnection()
    {
        var replacement = new Mock<IConnection>();
        connection.SetupGet(current => current.IsOpen).Returns(true);
        connection.Setup(current => current.CreateChannelAsync(
            It.IsAny<CreateChannelOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(channel.Object);
        replacement.Setup(current => current.CreateChannelAsync(
            It.IsAny<CreateChannelOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(channel.Object);
        factory.SetupSequence(source => source.CreateConnectionAsync(It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult(connection.Object))
            .Returns(Task.FromResult(replacement.Object));
        var publisher = new RabbitMqDocumentUploadPublisher(Options.Create(settings), factory.Object);

        await publisher.PublishAsync(job);
        await publisher.PublishAsync(job);
        factory.Verify(source => source.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Once);
        connection.SetupGet(current => current.IsOpen).Returns(false);

        await publisher.PublishAsync(job);
        await publisher.DisposeAsync();

        factory.Verify(source => source.CreateConnectionAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        connection.Verify(current => current.DisposeAsync(), Times.Once);
        replacement.Verify(current => current.DisposeAsync(), Times.Once);
        channel.Verify(current => current.BasicPublishAsync("", settings.Queue, true,
            It.Is<BasicProperties>(properties => properties.Persistent),
            It.Is<ReadOnlyMemory<byte>>(body => JsonSerializer.Deserialize<DocumentUploadJob>(body.ToArray(), (JsonSerializerOptions?)null) == job),
            It.IsAny<CancellationToken>()), Times.Exactly(3));
    }

    [Fact]
    public async Task Publish_ConvertsBrokerFailureToQueueUnavailable()
    {
        IOException cause = new("Connection failed");
        factory.Setup(source => source.CreateConnectionAsync(It.IsAny<CancellationToken>())).ThrowsAsync(cause);
        await using var publisher = new RabbitMqDocumentUploadPublisher(Options.Create(settings), factory.Object);

        var exception = await Assert.ThrowsAsync<DocumentUploadQueueUnavailableException>(() => publisher.PublishAsync(job));

        Assert.Same(cause, exception.InnerException);
    }
}
