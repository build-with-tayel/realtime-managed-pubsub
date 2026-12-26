using OrderTracker.Interfaces.WebPubSub;
using OrderTracker.Models.Orders;
using OrderTracker.Models.WebPubSub;

namespace OrderTracker.Services.WebPubSub;

public sealed class LoggingOrderPublisher(ILogger<LoggingOrderPublisher> logger) : IOrderPublisher
{
    public Task<OrderPublishOutcome> PublishAsync(Order order, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        logger.LogInformation("Local publish: order {OrderId} version {Version} status {Status} group {Group}",
            order.Id, order.Version, order.Status, OrderGroupName.ForOrder(order.Id));

        return Task.FromResult(OrderPublishOutcome.Logged);
    }
}
