using OrderTracker.Models.Orders;
using OrderTracker.Models.WebPubSub;

namespace OrderTracker.Interfaces.WebPubSub;

public interface IOrderPublisher
{
    Task<OrderPublishOutcome> PublishAsync(Order order, CancellationToken cancellationToken);
}
