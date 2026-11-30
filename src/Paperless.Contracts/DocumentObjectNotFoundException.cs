namespace Paperless.Contracts;

public sealed class DocumentObjectNotFoundException(string key, Exception innerException)
    : Exception($"Document object '{key}' was not found.", innerException);
