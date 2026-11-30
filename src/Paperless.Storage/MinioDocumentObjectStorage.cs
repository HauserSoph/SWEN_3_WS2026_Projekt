using System.Runtime.CompilerServices;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;

using Paperless.Contracts;

namespace Paperless.Storage;

public sealed class MinioDocumentObjectStorage(StorageOptions options) : IDocumentObjectStorage, IDisposable
{
    private readonly IMinioClient client = new MinioClient()
        .WithEndpoint(options.Endpoint)
        .WithCredentials(options.AccessKey, options.SecretKey)
        .WithSSL(options.UseTls)
        .Build();

    public async Task PutAsync(string key, Stream content, long length, string contentType, CancellationToken ct)
    {
        var request = new PutObjectArgs().WithBucket(options.Bucket).WithObject(key)
            .WithStreamData(content).WithObjectSize(length).WithContentType(contentType);
        try
        {
            await client.PutObjectAsync(request, ct);
        }
        catch (Exception exception) when (IsStorageFailure(exception, ct))
        {
            throw new DocumentStorageUnavailableException(exception);
        }
    }

    public async Task DownloadAsync(string key, Stream destination, CancellationToken ct)
    {
        var request = new GetObjectArgs().WithBucket(options.Bucket).WithObject(key)
            .WithCallbackStream((source, token) => source.CopyToAsync(destination, token));
        try
        {
            await client.GetObjectAsync(request, ct);
        }
        catch (ObjectNotFoundException exception)
        {
            throw new DocumentObjectNotFoundException(key, exception);
        }
        catch (Exception exception) when (IsStorageFailure(exception, ct))
        {
            throw new DocumentStorageUnavailableException(exception);
        }
    }

    public async IAsyncEnumerable<string> ListKeysAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        var request = new ListObjectsArgs().WithBucket(options.Bucket).WithPrefix(prefix).WithRecursive(true);
        await using var items = client.ListObjectsEnumAsync(request, ct).GetAsyncEnumerator(ct);
        while (true)
        {
            try
            {
                if (!await items.MoveNextAsync())
                {
                    break;
                }
            }
            catch (Exception exception) when (IsStorageFailure(exception, ct))
            {
                throw new DocumentStorageUnavailableException(exception);
            }
            yield return items.Current.Key;
        }
    }

    public async Task RemoveAsync(string key, CancellationToken ct)
    {
        try
        {
            await client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(options.Bucket).WithObject(key), ct);
        }
        catch (ObjectNotFoundException)
        {
            // Removing an absent object is already complete.
        }
        catch (Exception exception) when (IsStorageFailure(exception, ct))
        {
            throw new DocumentStorageUnavailableException(exception);
        }
    }

    private static bool IsStorageFailure(Exception exception, CancellationToken ct) =>
        exception is MinioException or HttpRequestException
        || exception is OperationCanceledException && !ct.IsCancellationRequested;

    public void Dispose() => client.Dispose();
}
