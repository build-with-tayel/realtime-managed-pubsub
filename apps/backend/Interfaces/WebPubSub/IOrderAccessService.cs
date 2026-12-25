using OrderTracker.Contracts.WebPubSub;
using OrderTracker.Models.Orders;

namespace OrderTracker.Interfaces.WebPubSub;

public interface IOrderAccessService
{
    Task<OrderAccessResponse?> CreateAsync(Order order, CancellationToken cancellationToken);
}
