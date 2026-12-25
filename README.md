# Realtime Azure Web PubSub

Phase 06 of the real-time order tracking educational series explores Azure Web PubSub, a managed WebSocket service. The backend creates and advances orders through ordinary HTTP endpoints and issues short-lived client access URLs for order-specific groups.

## Backend

Requires .NET SDK 11.0.101 or a compatible patch version.

From the repository root:

```bash
dotnet build apps/backend/OrderTracker.sln
dotnet run --project apps/backend/OrderTracker.csproj --launch-profile http
curl http://localhost:5066/health
```

Open the repository root in VS Code and select **Backend: Debug API** to build and debug using the C# extension.

## Order endpoints

| Method | Path | Purpose |
|---|---|---|
| POST | `/orders` | Create an order at Placed, version 0. |
| GET | `/orders/{id}` | Retrieve its current snapshot. |
| POST | `/orders/{id}/advance` | Advance the lifecycle and increment the version. |
| POST | `/orders/{id}/negotiate` | Issue a client access URL valid for up to five minutes for the order group. |

Orders progress through Placed, Preparing, OnTheWay and Delivered. A delivered order remains unchanged when advanced.

## Azure Web PubSub configuration

Set the service endpoint and hub using environment variables or application configuration.

| Configuration | Purpose |
|---|---|
| `WebPubSub__Endpoint` | HTTPS service base URL, for example `https://<resource>.webpubsub.azure.com`. |
| `WebPubSub__Hub` | Hub name; defaults to `orders`. |
| `WebPubSub__ManagedIdentityClientId` | Optional user-assigned managed identity client ID; leave blank for the default credential chain. |

The backend uses `DefaultAzureCredential` from Azure Identity. For local cloud access, sign in with an authorized developer identity (such as Azure CLI); in Azure, assign an identity to the hosting application. The identity needs the Web PubSub data actions for generating client tokens and connecting clients. The built-in Web PubSub Service Owner role includes them; a custom resource-scoped role can restrict permissions further. See [managed identity authorization](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-authorize-from-managed-identity).

The in-memory order endpoints work locally with the service endpoint left blank; negotiation returns HTTP 503 until Web PubSub is configured. Requests for unknown orders return HTTP 404.

## Negotiation

For an existing order, the SDK requests a token with a maximum lifetime of five minutes and initial membership of exactly `order:{id}`. The client receives no roles granting group joins or group publishing. The response carries the URL, group and maximum requested lifetime in seconds (`maxLifetimeSeconds`); the Azure SDK can round the lifetime down to whole minutes. It uses `Cache-Control: no-store`.

Treat the client access URL as a bearer credential. Keep it out of application logs and refresh it when reconnecting. The sample validates that the order exists; production applications should authenticate callers and authorize access to each order before issuing a token. See [client access URL generation](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-generate-client-access-url).

Broadcasting status updates to managed groups and configuring Azure infrastructure are subsequent steps.
