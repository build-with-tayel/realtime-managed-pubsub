using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Messaging.WebPubSub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using OrderTracker.Contracts.WebPubSub;
using OrderTracker.Models.Orders;
using OrderTracker.Services.WebPubSub;

namespace OrderTracker.Api.Tests;

public sealed class OrderPublishingTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Fact]
    public async Task AdvancePublishesChangedSnapshotsOnlyToTheMatchingGroup()
    {
        using var transport = new PublishTransport();
        using var sdkHttp = new HttpClient(transport);
        var logger = new CapturingLogger();
        using WebApplicationFactory<Program> configured = CreateManagedFactory(sdkHttp, logger);
        using HttpClient http = configured.CreateClient();

        Order first = await CreateOrder(http);
        Order second = await CreateOrder(http);
        Assert.Empty(transport.Requests);

        Order current = first;
        foreach (OrderStatus status in new[] { OrderStatus.Preparing, OrderStatus.OnTheWay, OrderStatus.Delivered })
        {
            Order updated = await AdvanceOrder(http, first.Id, "Published");
            Assert.Equal(status, updated.Status);
            Assert.Equal(current.Version + 1, updated.Version);
            current = updated;
        }

        Assert.Equal(current, await AdvanceOrder(http, first.Id, "Unchanged"));
        using HttpResponseMessage missing = await http.PostAsync("/orders/missing/advance", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Order other = await AdvanceOrder(http, second.Id, "Published");

        PublishedRequest[] requests = transport.Requests.ToArray();
        Assert.Equal(4, requests.Length);
        for (int index = 0; index < 3; index++)
        {
            OrderStatusChangedMessage message = ReadMessage(requests[index], first.Id);
            Assert.Equal(index + 1, message.Order.Version);
            Assert.Equal((OrderStatus)(index + 1), message.Order.Status);
        }

        Assert.Equal(current, ReadMessage(requests[2], first.Id).Order);
        Assert.Equal(other, ReadMessage(requests[3], second.Id).Order);
        Assert.Contains(logger.Messages, message => message.Contains("Published order") && message.Contains("version 3"));
    }

    [Fact]
    public async Task FailedPublishReturnsCommittedSnapshotAndFailureHeader()
    {
        using var transport = new PublishTransport(HttpStatusCode.Forbidden);
        using var sdkHttp = new HttpClient(transport);
        var logger = new CapturingLogger();
        using WebApplicationFactory<Program> configured = CreateManagedFactory(sdkHttp, logger);
        using HttpClient http = configured.CreateClient();

        Order order = await CreateOrder(http);
        Order advanced = await AdvanceOrder(http, order.Id, "Failed");
        Assert.Equal(OrderStatus.Preparing, advanced.Status);
        Assert.Equal(1, advanced.Version);
        Assert.Equal(advanced, await http.GetFromJsonAsync<Order>($"/orders/{order.Id}", JsonOptions));
        Assert.Single(transport.Requests);
        Assert.Contains(logger.Messages, message => message.Contains("publish failed") && message.Contains("403"));
        Assert.DoesNotContain(logger.Messages, message => message.Contains("sensitive-test-placeholder"));
    }

    [Fact]
    public async Task OfflineModeLogsChangesAndRejectsNegotiationWithoutAService()
    {
        using HttpClient http = factory.CreateClient();
        Order order = await CreateOrder(http);
        Assert.Equal(OrderStatus.Preparing, (await AdvanceOrder(http, order.Id, "Logged")).Status);
        using HttpResponseMessage negotiation = await http.PostAsync($"/orders/{order.Id}/negotiate", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, negotiation.StatusCode);
        Assert.True(negotiation.Headers.CacheControl?.NoStore);
    }

    [Theory]
    [InlineData("Development", HttpStatusCode.OK)]
    [InlineData("Staging", HttpStatusCode.OK)]
    [InlineData("Production", HttpStatusCode.NotFound)]
    public async Task DocumentationIsGatedByEnvironment(string environment, HttpStatusCode expectedStatus)
    {
        using WebApplicationFactory<Program> configured = factory.WithWebHostBuilder(host =>
            host.UseEnvironment(environment));
        using HttpClient http = configured.CreateClient();
        using HttpResponseMessage swagger = await http.GetAsync("/swagger/index.html");
        using HttpResponseMessage openApi = await http.GetAsync("/openapi/v1.json");
        Assert.Equal(expectedStatus, swagger.StatusCode);
        Assert.Equal(expectedStatus, openApi.StatusCode);

        if (expectedStatus == HttpStatusCode.OK)
        {
            using JsonDocument document = JsonDocument.Parse(await openApi.Content.ReadAsStringAsync());
            JsonElement paths = document.RootElement.GetProperty("paths");
            JsonElement negotiation = paths.GetProperty("/orders/{id}/negotiate").GetProperty("post");
            JsonElement example = negotiation.GetProperty("responses").GetProperty("200")
                .GetProperty("content").GetProperty("application/json").GetProperty("example");
            Assert.Equal("wss://example.webpubsub.azure.com/client/hubs/orders?access_token=REDACTED",
                example.GetProperty("url").GetString());
            Assert.Equal("order:ORD-0001", example.GetProperty("group").GetString());
        }
    }

    private WebApplicationFactory<Program> CreateManagedFactory(HttpClient sdkHttp, CapturingLogger logger)
    {
        return factory.WithWebHostBuilder(host =>
        {
            host.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["WebPubSub:Endpoint"] = "https://example.webpubsub.azure.com" }));
            host.ConfigureTestServices(services =>
            {
                services.RemoveAll<WebPubSubServiceClient>();
                var options = new WebPubSubServiceClientOptions { Transport = new HttpClientTransport(sdkHttp) };
                options.Retry.MaxRetries = 0;
                services.AddSingleton(new WebPubSubServiceClient(
                    new Uri("https://example.webpubsub.azure.com"), "orders", new TestCredential(), options));
                services.RemoveAll<ILogger<AzureOrderPublisher>>();
                services.AddSingleton<ILogger<AzureOrderPublisher>>(logger);
            });
        });
    }

    private static OrderStatusChangedMessage ReadMessage(PublishedRequest request, string orderId)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"/api/hubs/orders/groups/order:{orderId}/:send", request.Path);
        Assert.Equal("application/json", request.ContentType);
        Assert.Equal("Bearer", request.AuthorizationScheme);
        using JsonDocument json = JsonDocument.Parse(request.Body);
        Assert.Equal("OrderStatusChanged", json.RootElement.GetProperty("type").GetString());
        Assert.Equal(orderId, json.RootElement.GetProperty("order").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.String, json.RootElement.GetProperty("order").GetProperty("status").ValueKind);
        return Assert.IsType<OrderStatusChangedMessage>(
            JsonSerializer.Deserialize<OrderStatusChangedMessage>(request.Body, JsonOptions));
    }

    private static async Task<Order> CreateOrder(HttpClient http)
    {
        using HttpResponseMessage response = await http.PostAsync("/orders", null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return Assert.IsType<Order>(await response.Content.ReadFromJsonAsync<Order>(JsonOptions));
    }

    private static async Task<Order> AdvanceOrder(HttpClient http, string id, string outcome)
    {
        using HttpResponseMessage response = await http.PostAsync($"/orders/{id}/advance", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(outcome, Assert.Single(response.Headers.GetValues("X-Order-Publish-Status")));
        return Assert.IsType<Order>(await response.Content.ReadFromJsonAsync<Order>(JsonOptions));
    }

    private sealed record PublishedRequest(HttpMethod Method, string Path, string? ContentType,
        string? AuthorizationScheme, string Body);

    private sealed class PublishTransport(HttpStatusCode status = HttpStatusCode.Accepted) : HttpMessageHandler
    {
        public ConcurrentQueue<PublishedRequest> Requests { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(new PublishedRequest(
                request.Method,
                Uri.UnescapeDataString(request.RequestUri!.AbsolutePath),
                request.Content?.Headers.ContentType?.MediaType,
                request.Headers.Authorization?.Scheme,
                request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken)));

            return new HttpResponseMessage(status)
            {
                Content = status == HttpStatusCode.Accepted
                    ? null
                    : new StringContent("""{"error":{"code":"Forbidden","message":"sensitive-test-placeholder"}}""",
                        Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("test-only-credential", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(
            TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class CapturingLogger : ILogger<AzureOrderPublisher>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Enqueue(formatter(state, exception));
            if (exception is not null)
            {
                Messages.Enqueue(exception.ToString());
            }
        }
    }
}
