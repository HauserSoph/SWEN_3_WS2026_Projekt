using System.Net;
using Paperless.Contracts;

namespace Paperless.OcrWorker;

internal static class OcrRetryPolicy
{
    public static bool ShouldRetry(Exception exception, bool redelivered)
    {
        if (redelivered)
        {
            return false;
        }

        return exception switch
        {
            DocumentStorageUnavailableException { InnerException: Exception inner } => IsTransientStorageFailure(inner),
            HttpRequestException http => IsTransientHttpFailure(http),
            IOException and not FileNotFoundException => true,
            OperationCanceledException => true,
            _ => false
        };
    }

    private static bool IsTransientStorageFailure(Exception exception) =>
        exception is not HttpRequestException http || IsTransientHttpFailure(http);

    private static bool IsTransientHttpFailure(HttpRequestException exception) =>
        exception.StatusCode is null or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
        || (int)exception.StatusCode.Value >= 500;
}
