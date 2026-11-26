namespace Paperless.Api.Messaging;

public sealed class DocumentUploadQueueUnavailableException(Exception innerException)
    : Exception("The document upload queue is temporarily unavailable.", innerException);
