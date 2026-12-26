namespace OrderTracker.Services.WebPubSub;

public static class OrderGroupName
{
    public static string ForOrder(string orderId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(orderId);
        if (!orderId.StartsWith("ORD-", StringComparison.Ordinal) ||
            orderId.Length is < 8 or > 23 ||
            !orderId[4..].All(char.IsAsciiDigit))
        {
            throw new ArgumentException("An order ID must use the ORD- prefix and numeric identifier.", nameof(orderId));
        }

        return $"order:{orderId}";
    }
}
