using System.Runtime.CompilerServices;
using Minio;
using Minio.DataModel.Args;
using Minio.Exceptions;

namespace Paperless.Contracts;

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
        catch (Exception exception) when (exception is MinioException or HttpRequestException
            || exception is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new DocumentStorageUnavailableException(exception);
        }
    }

    public async Task DownloadAsync(string key, Stream destination, CancellationToken ct)
    {
        var request = new GetObjectArgs().WithBucket(options.Bucket).WithObject(key)
            .WithCallbackStream((source, token) => source.CopyToAsync(destination, token));
        await client.GetObjectAsync(request, ct);
    }

    public async IAsyncEnumerable<string> ListKeysAsync(string prefix, [EnumeratorCancellation] CancellationToken ct)
    {
        var request = new ListObjectsArgs().WithBucket(options.Bucket).WithPrefix(prefix).WithRecursive(true);
        await foreach (var item in client.ListObjectsEnumAsync(request, ct))
        {
            yield return item.Key;
        }
    }

    public async Task RemoveAsync(string key, CancellationToken ct)
    {
        await client.RemoveObjectAsync(new RemoveObjectArgs().WithBucket(options.Bucket).WithObject(key), ct);
    }

    public void Dispose() => client.Dispose();
}
