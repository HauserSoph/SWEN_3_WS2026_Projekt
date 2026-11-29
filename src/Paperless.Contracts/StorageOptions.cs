namespace Paperless.Contracts;

public sealed class StorageOptions
{
    public string IncomingPath { get; set; } = "/tmp/paperless/incoming";
    public string Endpoint { get; set; } = "localhost:9000";
    public string AccessKey { get; set; } = "paperless";
    public string SecretKey { get; set; } = "paperless-local";
    public string Bucket { get; set; } = "paperless";
    public bool UseTls { get; set; }
}
