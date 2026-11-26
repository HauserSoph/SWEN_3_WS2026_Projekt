namespace Paperless.OcrWorker;

public sealed class OcrException(string message, Exception? innerException = null)
    : Exception(message, innerException);
