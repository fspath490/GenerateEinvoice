using Azure.Data.Tables;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Azure.Storage.Blobs;
using Azure.Storage.Files.Shares;
using GenerateEinvoice.Handlers;
using GenerateEinvoice.Interfaces;
using GenerateEinvoice.Models;
using GenerateInvoice.Interfaces;
using Microsoft.Azure.Functions.Worker.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = FunctionsApplication.CreateBuilder(args);

builder.ConfigureFunctionsWebApplication();

builder.Services.AddOptions<ZugferdHandlerOptions>()
    .Bind(builder.Configuration)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOptions<ScreenPrintHandlerOptions>()
    .Bind(builder.Configuration)
    .ValidateDataAnnotations()
    .ValidateOnStart();

builder.Services.AddOpenTelemetry()
       .UseAzureMonitor();

builder.Services.AddSingleton<TableServiceClient>(provider =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var tableStorageUri = configuration["StorageAccountConnectionString"];
    if (string.IsNullOrWhiteSpace(tableStorageUri))
        throw new ArgumentException("StorageAccountConnectionString configuration is missing.");
    return new TableServiceClient(new Uri(tableStorageUri), new DefaultAzureCredential());
});

builder.Services.AddKeyedSingleton<ServiceBusClient>(ServiceBusKey.Interfaces, (provider,key) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var serviceBusNamespace = configuration["ServiceBusNamespace"];
    if (string.IsNullOrWhiteSpace(serviceBusNamespace))
        throw new ArgumentException("ServiceBusNamespace configuration is missing.");
    return new ServiceBusClient(serviceBusNamespace, new DefaultAzureCredential());
});

// Register the ServiceBusClient for AdvancedForms
builder.Services.AddKeyedSingleton<ServiceBusClient>(ServiceBusKey.ScreenPrint, (provider, key) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var serviceBusNamespace = configuration["AdvancedFormsServiceBusNamespace"];
    if (string.IsNullOrWhiteSpace(serviceBusNamespace))
        throw new ArgumentException("AdvancedFormsServiceBusNamespace configuration is missing.");
    return new ServiceBusClient(serviceBusNamespace, new DefaultAzureCredential());
});

builder.Services.AddKeyedSingleton<BlobServiceClient>(StorageAccountKey.Interfaces, (provider, key) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var blobServiceUri = configuration["BlobServiceUri"];
    if (string.IsNullOrWhiteSpace(blobServiceUri))
        throw new ArgumentException("BlobServiceUri configuration is missing.");
    return new BlobServiceClient(new Uri(blobServiceUri), new DefaultAzureCredential());
});

// Register the ServiceBusClient for AdvancedForms
builder.Services.AddKeyedSingleton<BlobServiceClient>(StorageAccountKey.ScreenPrint, (provider, key) =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var blobServiceUri = configuration["AdvancedFormsStorageAccountConnString"];
    if (string.IsNullOrWhiteSpace(blobServiceUri))
        throw new ArgumentException("AdvancedFormsStorageAccountConnString configuration is missing.");
    return new BlobServiceClient(new Uri(blobServiceUri), new DefaultAzureCredential());
});

builder.Services.AddSingleton<ShareServiceClient>(provider =>
{
    var configuration = provider.GetRequiredService<IConfiguration>();
    var fileShareUri = configuration["fileShareUri"];
    if (string.IsNullOrWhiteSpace(fileShareUri))
        throw new ArgumentException("fileShareUri configuration is missing.");
    return new ShareServiceClient(new Uri(fileShareUri), new DefaultAzureCredential());
});

builder.Services.AddSingleton<ICreateZugferdPdfDocumentHandler, CreateZugferdPdfDocumentHandler>();
builder.Services.AddSingleton<ICreateScreenPrintFileHandler, CreateScreenPrintFileHandler>();
builder.Build().Run();
