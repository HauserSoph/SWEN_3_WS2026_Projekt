namespace Paperless.Contracts;

public sealed class StorageOptions
{
    public string IncomingPath { get; set; } = "/tmp/paperless/incoming";
    public string ProcessedPath { get; set; } = "/tmp/paperless/processed";
}
