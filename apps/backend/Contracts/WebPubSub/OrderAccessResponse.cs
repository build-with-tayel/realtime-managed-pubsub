namespace OrderTracker.Contracts.WebPubSub;

public sealed record OrderAccessResponse(
    Uri Url,
    string Group,
    int MaxLifetimeSeconds);
