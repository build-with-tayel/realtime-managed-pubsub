using Azure;
using Azure.Core;
using Azure.Identity;
using Azure.Messaging.WebPubSub;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using OrderTracker.Contracts.WebPubSub;
using OrderTracker.Interfaces.WebPubSub;
using OrderTracker.Models.Orders;
using OrderTracker.Models.WebPubSub;

namespace OrderTracker.Services.WebPubSub;

public sealed class AzureOrderPublisher(
    WebPubSubServiceClient client,
    IOptions<JsonOptions> jsonOptions,
    ILogger<AzureOrderPublisher> logger) : IOrderPublisher
{
    public async Task<OrderPublishOutcome> PublishAsync(Order order, CancellationToken cancellationToken)
    {
        string group = OrderGroupName.ForOrder(order.Id);
        var message = new OrderStatusChangedMessage(order);

        try
        {
            using RequestContent content = RequestContent.Create(
                BinaryData.FromObjectAsJson(message, jsonOptions.Value.SerializerOptions));

            Response response = await client.SendToGroupAsync(
                group, content, ContentType.ApplicationJson,
                excluded: null, context: new RequestContext { CancellationToken = cancellationToken });

            logger.LogInformation(
                "Published order {OrderId} version {Version} status {Status} to group {Group}; service status {ServiceStatus}",
                order.Id, order.Version, order.Status, group, response.Status);

            return OrderPublishOutcome.Published;
        }
        catch (AuthenticationFailedException)
        {
            logger.LogWarning("Web PubSub authentication failed for order {OrderId} version {Version} group {Group}",
                order.Id, order.Version, group);
            return OrderPublishOutcome.Failed;
        }
        catch (RequestFailedException exception)
        {
            logger.LogWarning("Web PubSub publish failed for order {OrderId} version {Version} group {Group}; service status {ServiceStatus}",
                order.Id, order.Version, group, exception.Status);
            return OrderPublishOutcome.Failed;
        }
    }
}
