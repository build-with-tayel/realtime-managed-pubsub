namespace OrderTracker.Models.WebPubSub;

public enum OrderPublishOutcome
{
    Published,
    Logged,
    Failed,
    Unchanged
}
