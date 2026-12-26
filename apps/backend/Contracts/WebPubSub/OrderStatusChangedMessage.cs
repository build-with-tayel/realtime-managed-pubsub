using OrderTracker.Models.Orders;

namespace OrderTracker.Contracts.WebPubSub;

public sealed record OrderStatusChangedMessage(Order Order)
{
    public string Type => "OrderStatusChanged";
}
