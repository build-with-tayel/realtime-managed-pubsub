using Azure.Messaging.WebPubSub;
using OrderTracker.Contracts.WebPubSub;
using OrderTracker.Interfaces.WebPubSub;
using OrderTracker.Models.Orders;

namespace OrderTracker.Services.WebPubSub;

public sealed class AzureOrderAccessService(WebPubSubServiceClient? client) : IOrderAccessService
{
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);

    public async Task<OrderAccessResponse?> CreateAsync(Order order, CancellationToken cancellationToken)
    {
        if (client is null)
        {
            return null;
        }

        string group = OrderGroupName.ForOrder(order.Id);
        Uri url = await client.GetClientAccessUriAsync(
            expiresAfter: TokenLifetime,
            roles: Array.Empty<string>(),
            groups: [group],
            cancellationToken: cancellationToken);

        return new OrderAccessResponse(url, group, (int)TokenLifetime.TotalSeconds);
    }
}
