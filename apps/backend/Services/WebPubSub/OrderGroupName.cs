namespace OrderTracker.Services.WebPubSub;

public static class OrderGroupName
{
    public static string ForOrder(string orderId) => $"order:{orderId}";
}
