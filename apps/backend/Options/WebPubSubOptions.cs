namespace OrderTracker.Options;

public sealed class WebPubSubOptions
{
    public const string SectionName = "WebPubSub";

    public string Endpoint { get; set; } = string.Empty;

    public string Hub { get; set; } = "orders";

    public string ManagedIdentityClientId { get; set; } = string.Empty;

    public bool HasEndpoint => !string.IsNullOrWhiteSpace(Endpoint);

    public bool HasValidEndpoint()
    {
        return !HasEndpoint ||
            (Uri.TryCreate(Endpoint, UriKind.Absolute, out Uri? uri) &&
             uri.Scheme == Uri.UriSchemeHttps &&
             uri.UserInfo.Length == 0 &&
             uri.AbsolutePath == "/" &&
             uri.Query.Length == 0 &&
             uri.Fragment.Length == 0);
    }

    public bool HasValidHub()
    {
        return Hub is { Length: > 0 and <= 128 } &&
            char.IsAsciiLetter(Hub[0]) &&
            Hub.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    }

    public bool HasValidManagedIdentity()
    {
        return string.IsNullOrWhiteSpace(ManagedIdentityClientId) ||
            Guid.TryParse(ManagedIdentityClientId, out _);
    }
}
