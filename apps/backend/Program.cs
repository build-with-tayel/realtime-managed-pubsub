using System.Text.Json.Serialization;
using Azure.Identity;
using Azure.Messaging.WebPubSub;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.Extensions.Options;
using OrderTracker.Contracts.Health;
using OrderTracker.Endpoints.Orders;
using OrderTracker.Interfaces.Orders;
using OrderTracker.Interfaces.WebPubSub;
using OrderTracker.OpenApi;
using OrderTracker.Options;
using OrderTracker.Services.Orders;
using OrderTracker.Services.WebPubSub;

var builder = WebApplication.CreateBuilder(args);

string? applicationInsightsConnectionString = builder.Configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
{
    builder.Services.AddOpenTelemetry().UseAzureMonitor(options =>
        options.ConnectionString = applicationInsightsConnectionString);
}

builder.Services.AddSingleton<IOrderStore, InMemoryOrderStore>();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddOpenApi(options =>
    options.AddOperationTransformer<ResponseExampleTransformer>());

builder.Services.AddOptions<WebPubSubOptions>()
    .Bind(builder.Configuration.GetSection(WebPubSubOptions.SectionName))
    .Validate(options => options.HasValidEndpoint(), "WebPubSub:Endpoint must be an HTTPS service base URL.")
    .Validate(options => options.HasValidHub(), "WebPubSub:Hub must begin with a letter and contain only letters, digits or underscores.")
    .Validate(options => options.HasValidManagedIdentity(), "WebPubSub:ManagedIdentityClientId must be a valid client ID.")
    .ValidateOnStart();

builder.Services.AddSingleton(services =>
{
    WebPubSubOptions options = services.GetRequiredService<IOptions<WebPubSubOptions>>().Value;
    var credentialOptions = new DefaultAzureCredentialOptions();
    if (!string.IsNullOrWhiteSpace(options.ManagedIdentityClientId))
    {
        credentialOptions.ManagedIdentityClientId = options.ManagedIdentityClientId;
    }

    var clientOptions = new WebPubSubServiceClientOptions();
    clientOptions.Diagnostics.IsLoggingContentEnabled = false;

    return new WebPubSubServiceClient(
        new Uri(options.Endpoint), options.Hub, new DefaultAzureCredential(credentialOptions), clientOptions);
});

builder.Services.AddSingleton<AzureOrderPublisher>();
builder.Services.AddSingleton<LoggingOrderPublisher>();
builder.Services.AddSingleton<IOrderPublisher>(services =>
    services.GetRequiredService<IOptions<WebPubSubOptions>>().Value.HasEndpoint
        ? services.GetRequiredService<AzureOrderPublisher>()
        : services.GetRequiredService<LoggingOrderPublisher>());

builder.Services.AddSingleton<IOrderAccessService>(services =>
    new AzureOrderAccessService(
        services.GetRequiredService<IOptions<WebPubSubOptions>>().Value.HasEndpoint
            ? services.GetRequiredService<WebPubSubServiceClient>()
            : null));

var app = builder.Build();

if (app.Environment.IsDevelopment() || app.Environment.IsStaging())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.RoutePrefix = "swagger";
        options.SwaggerEndpoint("/openapi/v1.json", "Order Tracker v1");
    });
}

app.MapGet("/health", () => TypedResults.Ok(new HealthResponse("Healthy")))
    .WithName("GetHealth")
    .WithSummary("Check API health")
    .WithDescription("Returns a small response when the order API is ready to accept requests.")
    .WithTags("Health")
    .Produces<HealthResponse>(StatusCodes.Status200OK);

app.MapCreateOrderEndpoint();
app.MapGetOrderEndpoint();
app.MapAdvanceOrderEndpoint();
app.MapNegotiateOrderEndpoint();

app.Run();

public partial class Program;
