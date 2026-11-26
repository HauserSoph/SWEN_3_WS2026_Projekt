namespace Paperless.Contracts;

public sealed record DocumentUploadJob(
    int Version,
    Guid DocumentId,
    string FileName,
    string ContentType,
    long Length,
    string StagedFilePath);
