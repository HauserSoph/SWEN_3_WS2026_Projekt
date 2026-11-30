namespace Paperless.Contracts;

public sealed class DocumentStorageUnavailableException(Exception innerException)
    : Exception("The document object storage is unavailable.", innerException);
