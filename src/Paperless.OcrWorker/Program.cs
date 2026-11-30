using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Paperless.Contracts;
using Paperless.Storage;
using Paperless.Dal;
using Paperless.OcrWorker;

if (args is ["--ocr-file", var pdfPath])
{
    try
    {
        string text = await new PdfTextRecognizer().RecognizeAsync(pdfPath);
        Console.WriteLine(text);
        return 0;
    }
    catch (Exception exception) when (exception is OcrException or IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine(exception.Message);
        return 1;
    }
}

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMQ"));
builder.Services.Configure<StorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.AddSingleton<IDocumentObjectStorage>(services =>
    new MinioDocumentObjectStorage(services.GetRequiredService<IOptions<StorageOptions>>().Value));
DalAssembly.AddDatabase(builder.Services, builder.Configuration.GetConnectionString("Paperless")
    ?? throw new InvalidOperationException("Connection string 'Paperless' missing."));
builder.Services.AddSingleton<PdfTextRecognizer>();
builder.Services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(5)
})
{
    BaseAddress = new Uri(builder.Configuration["Elasticsearch:Url"] ?? "http://localhost:9200"),
    Timeout = TimeSpan.FromSeconds(15)
});
builder.Services.AddSingleton<ElasticsearchTextIndex>();
builder.Services.AddHostedService<UploadWorker>();
await builder.Build().RunAsync();
return 0;
