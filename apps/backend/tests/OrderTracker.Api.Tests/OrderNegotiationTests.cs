using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Messaging.WebPubSub;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OrderTracker.Contracts.WebPubSub;

namespace OrderTracker.Api.Tests;

public sealed class OrderNegotiationTests(WebApplicationFactory<Program> factory) : IClassFixture<WebApplicationFactory<Program>>
{
    [Fact]
    public async Task NegotiationRequestsOneGroupAndNoClientPermissions()
    {
        using var transport = new TokenTransport();
        using var sdkHttp = new HttpClient(transport);
        using WebApplicationFactory<Program> configured = CreateManagedFactory(sdkHttp);
        using HttpClient http = configured.CreateClient();

        string first = await CreateOrder(http);
        string second = await CreateOrder(http);
        Assert.Empty(transport.Requests);

        foreach (string id in new[] { first, second })
        {
            using HttpResponseMessage response = await http.PostAsync($"/orders/{id}/negotiate", null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);

            OrderAccessResponse access = Assert.IsType<OrderAccessResponse>(
                await response.Content.ReadFromJsonAsync<OrderAccessResponse>());
            Assert.Equal($"order:{id}", access.Group);
            Assert.Equal(300, access.MaxLifetimeSeconds);
            Assert.Equal("wss", access.Url.Scheme);
            Assert.Equal("/client/hubs/orders", access.Url.AbsolutePath);
            Assert.Equal("test-only-client-token", QueryHelpers.ParseQuery(access.Url.Query)["access_token"]);
        }

        using HttpResponseMessage unknown = await http.PostAsync("/orders/missing/negotiate", null);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.True(unknown.Headers.CacheControl?.NoStore);

        TokenRequest[] requests = transport.Requests.ToArray();
        Assert.Equal(2, requests.Length);
        AssertScope(requests[0], first);
        AssertScope(requests[1], second);
    }

    [Fact]
    public async Task FailedNegotiationReturnsUnavailableWithoutServiceErrorDetails()
    {
        using var transport = new TokenTransport(HttpStatusCode.Forbidden);
        using var sdkHttp = new HttpClient(transport);
        using WebApplicationFactory<Program> configured = CreateManagedFactory(sdkHttp);
        using HttpClient http = configured.CreateClient();
        string order = await CreateOrder(http);

        using HttpResponseMessage response = await http.PostAsync($"/orders/{order}/negotiate", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        Assert.DoesNotContain("sensitive-test-placeholder", await response.Content.ReadAsStringAsync());
        Assert.Single(transport.Requests);
    }

    private WebApplicationFactory<Program> CreateManagedFactory(HttpClient sdkHttp)
    {
        return factory.WithWebHostBuilder(host =>
        {
            host.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                new Dictionary<string, string?> { ["WebPubSub:Endpoint"] = "https://example.webpubsub.azure.com" }));
            host.ConfigureTestServices(services =>
            {
                services.RemoveAll<WebPubSubServiceClient>();
                var options = new WebPubSubServiceClientOptions { Transport = new HttpClientTransport(sdkHttp) };
                options.Retry.MaxRetries = 0;
                services.AddSingleton(new WebPubSubServiceClient(
                    new Uri("https://example.webpubsub.azure.com"), "orders", new TestCredential(), options));
            });
        });
    }

    private static async Task<string> CreateOrder(HttpClient http)
    {
        using HttpResponseMessage response = await http.PostAsync("/orders", null);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using JsonDocument json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetString()!;
    }

    private static void AssertScope(TokenRequest request, string orderId)
    {
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/hubs/orders/:generateToken", request.Uri.AbsolutePath);
        Assert.Equal("Bearer", request.AuthorizationScheme);
        var query = QueryHelpers.ParseQuery(request.Uri.Query);
        Assert.Equal($"order:{orderId}", Assert.Single(query["group"]));
        Assert.False(query.ContainsKey("role"));
        Assert.False(query.ContainsKey("roles"));
        Assert.True(int.TryParse(query["minutesToExpire"], out int minutes));
        Assert.InRange(minutes, 1, 5);
    }

    private sealed record TokenRequest(HttpMethod Method, Uri Uri, string? AuthorizationScheme);

    private sealed class TokenTransport(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public ConcurrentQueue<TokenRequest> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Enqueue(new TokenRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.Scheme));
            string body = status == HttpStatusCode.OK
                ? """{"token":"test-only-client-token"}"""
                : """{"error":{"code":"Forbidden","message":"sensitive-test-placeholder"}}""";
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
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
}
