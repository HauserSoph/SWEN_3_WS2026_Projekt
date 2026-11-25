using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Paperless.Api.Messaging;
using Paperless.OcrWorker;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<RabbitMqOptions>(builder.Configuration.GetSection("RabbitMQ"));
builder.Services.AddHostedService<UploadWorker>();
await builder.Build().RunAsync();
