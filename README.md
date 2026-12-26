# Realtime Azure Web PubSub

Phase 06 of the real-time order tracking educational series explores Azure Web PubSub, a managed WebSocket service. The backend creates and advances orders through ordinary HTTP endpoints and issues short-lived client access URLs for order-specific groups. Each status change is published to its matching group.

## Architecture

The API owns order state and authorization decisions. Azure Web PubSub manages persistent client connections and routes published messages to groups. The mobile client connects directly to the managed broker using a short-lived URL issued by the API.

```mermaid
flowchart LR
    App["Expo mobile app"] -->|"HTTP create, get, negotiate"| API["ASP.NET Core API"]
    Swagger["Swagger"] -->|"HTTP advance"| API
    API --> Store["In-memory order store"]
    API -->|"Managed identity: token + group send"| Broker["Azure Web PubSub"]
    App <-->|"Scoped WSS client connection"| Broker
    Broker --> Group1["order:ORD-0001"]
    Broker --> Group2["order:ORD-0002"]
    Group1 -->|"OrderStatusChanged"| App
    Group2 -->|"OrderStatusChanged"| App
```

### Order update sequence

```mermaid
sequenceDiagram
    participant App as Expo app
    participant API as Order API
    participant Broker as Azure Web PubSub
    participant Swagger

    App->>API: POST /orders
    API-->>App: 201 Created, version 0
    App->>API: POST /orders/id/negotiate
    API->>Broker: Generate scoped token using managed identity
    Broker-->>API: Client access token
    API-->>App: WSS URL, assigned group, no-store
    App->>Broker: Open WebSocket to assigned group
    App->>API: GET /orders/id
    API-->>App: Current snapshot
    Swagger->>API: POST /orders/id/advance
    API->>API: Commit next status and version
    API->>Broker: Publish OrderStatusChanged to order group
    Broker-->>App: JSON event
    API-->>Swagger: 200 OK, publish outcome
    App->>App: Apply newer matching snapshot
    Note over App,Broker: Negotiate a new URL on reconnect. Close at delivery.
```

## Backend

Requires .NET SDK 11.0.101 or a compatible patch version.

From the repository root:

```bash
dotnet build apps/backend/OrderTracker.sln
dotnet run --project apps/backend/OrderTracker.csproj --launch-profile http
curl http://localhost:5066/health
```

Open the repository root in VS Code and select **Backend: Debug API** to build and debug using the C# extension. [Swagger UI](http://localhost:5066/swagger) and [OpenAPI JSON](http://localhost:5066/openapi/v1.json) are available in Development and Staging.

## Order endpoints

| Method | Path | Purpose |
|---|---|---|
| POST | `/orders` | Create an order at Placed, version 0. |
| GET | `/orders/{id}` | Retrieve its current snapshot. |
| POST | `/orders/{id}/advance` | Advance the lifecycle, increment the version and publish the updated snapshot. |
| POST | `/orders/{id}/negotiate` | Issue a client access URL valid for up to five minutes for the order group. |

Orders progress through Placed, Preparing, OnTheWay and Delivered. A delivered order remains unchanged when advanced.

## Azure Web PubSub configuration

Set the service endpoint and hub using environment variables or application configuration.

| Configuration | Purpose |
|---|---|
| `WebPubSub__Endpoint` | HTTPS service base URL, for example `https://<resource>.webpubsub.azure.com`. |
| `WebPubSub__Hub` | Hub name; defaults to `orders`. |
| `WebPubSub__ManagedIdentityClientId` | Optional user-assigned managed identity client ID; leave blank for the default credential chain. |

The backend uses `DefaultAzureCredential` from Azure Identity. For local cloud access, sign in with an authorized developer identity (such as Azure CLI); in Azure, assign an identity to the hosting application. The identity needs the Web PubSub data actions for generating client tokens, connecting clients and publishing group messages. The built-in Web PubSub Service Owner role includes them; a custom resource-scoped role can restrict permissions further. See [managed identity authorization](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-authorize-from-managed-identity).

When the service endpoint is blank, the local logging publisher records each order change, including its group, version and status. Negotiation returns HTTP 503 until Web PubSub is configured. Requests for unknown orders return HTTP 404.

## Negotiation

For an existing order, the SDK requests a token with a maximum lifetime of five minutes and initial membership of exactly `order:{id}`. The client receives no roles granting group joins or group publishing. The response carries the URL, group and maximum requested lifetime in seconds (`maxLifetimeSeconds`); the Azure SDK can round the lifetime down to whole minutes. It uses `Cache-Control: no-store`.

Treat the client access URL as a bearer credential. Keep it out of application logs and refresh it when reconnecting. The sample validates that the order exists; production applications should authenticate callers and authorize access to each order before issuing a token. See [client access URL generation](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-generate-client-access-url).

## Publishing

A successful advance updates the in-memory order and passes the new snapshot to the configured publisher. The managed publisher sends JSON to the matching group, for example `order:ORD-0001`.

```json
{
  "type": "OrderStatusChanged",
  "order": {
    "id": "ORD-0001",
    "status": "Preparing",
    "updatedAt": "2026-12-25T12:01:00Z",
    "version": 1
  }
}
```

The advance response contains the current order snapshot and an `X-Order-Publish-Status` header:

| Value | Meaning |
|---|---|
| Published | The managed service accepted the group message. |
| Logged | The local publisher recorded the change. |
| Failed | The managed publish failed after the order state was committed. |
| Unchanged | The order was already Delivered; no new message was needed. |

The HTTP 200 snapshot remains the source of truth if notification fails. Retrieve the current order with GET to recover missed updates. Clients should compare versions because concurrent advances or reconnects can deliver snapshots out of order. Production durability would require a persistent store and an outbox or equivalent reliable publishing mechanism.

Publisher logs include order ID, version, status or service status, and group. Token URLs and Azure exception payloads are excluded.

## Verify the demo

For local development without Azure, run the backend and open Swagger. Create an order, advance it, and observe the response header `Logged` and a matching local publish log. Advance the order through Delivered and confirm a subsequent advance returns `Unchanged`.

With a configured Azure Web PubSub resource:

1. Create an order in Swagger and copy its ID.
2. In a separate terminal, run the Node.js watcher from the repository root:

   ```bash
   node scripts/watch-order.mjs ORD-0001
   ```

   Set `API_BASE_URL` for a different backend address. The script negotiates access internally, connects to the assigned group, reads the current snapshot and prints status changes without displaying the access URL.
3. Advance the matching order in Swagger. The header should report Published and the watcher should show the updated version.
4. Advance through Delivered; the watcher closes automatically.

A simple WebSocket client receives the JSON message body. For the service's JSON subprotocol and additional client behavior, see [Azure Web PubSub message protocol](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/reference-json-webpubsub-subprotocol).

## Backend tests

```bash
dotnet test apps/backend/OrderTracker.sln
```

The xUnit suite checks the order lifecycle, safe group naming, group isolation, actual SDK publish request JSON with an intercepted HTTP transport, publish failures, offline mode and environment-specific Swagger documentation. Live broker delivery requires a configured Azure resource.

## Mobile

The Expo SDK 58 TypeScript app creates orders using the REST API. Each active order receives its own Web PubSub connection because the negotiated token grants initial membership of one order group. The client uses the built-in WebSocket API, reads the current snapshot after connecting, and applies newer matching messages. A reconnect obtains a fresh access URL, with exponential retry delays from one to thirty seconds. Delivery or component unmount closes the connection and cancels pending requests and retries. The URL is held in memory for the connection attempt and is never displayed in the app or its error messages.

From the repository root:

```bash
cd apps/mobile
npm ci
cp .env.example .env.local
npx expo start
```

The iOS simulator uses `http://localhost:5066`; Android emulators use `http://10.0.2.2:5066`. A physical device needs the backend's LAN address and a reachable API listener.

With Azure configured, create two orders, confirm their Connected badges, and advance one order in Swagger. Only that card should progress. When an order is delivered, its connection closes and its badge shows Completed. After a transport interruption the client negotiates again and retrieves the latest snapshot.

Without Azure, order creation and REST helpers work while the client shows that managed Web PubSub is unavailable. The offline logging publisher does not deliver managed events.

Run the mobile connection smoke test using an intercepted negotiation response and simulated broker:

```bash
npm run smoke:client --prefix apps/mobile
```

It checks matching order updates, ignored stale and unrelated messages, fresh token negotiation, reconnect snapshot recovery, delivery cleanup and the offline error state.

## Azure infrastructure

`infra/main.bicep` is subscription scoped and defines separate resource groups and Web PubSub instances for dev, staging and prod through individual parameter files. Each environment includes a Linux App Service plan and web app, a system-assigned managed identity, Web PubSub, workspace-based Application Insights and Log Analytics. The Web PubSub module provisions one unit, the orders hub, Microsoft Entra authentication with local access keys disabled, and authenticated client access. It outputs the HTTPS service endpoint and hub name for the App Service configuration. The App Service uses .NET 11, Always On, HTTPS and the system-assigned identity through `AZURE_TOKEN_CREDENTIALS=ManagedIdentityCredential`. Persistent WebSocket connections terminate at Web PubSub.

All three parameter files default to `Free_F1` for the educational demo. The Free tier supports 20 concurrent connections and 20,000 messages per day per unit. Each active order uses one connection. Change `webPubSubSkuName` to `Standard_S1` when the free limits are insufficient; Standard is billable. Check subscription quota, regional availability and the [Azure Web PubSub pricing page](https://azure.microsoft.com/en-us/pricing/details/web-pubsub/) before provisioning. The [service limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-web-pubsub-service-limits) describe the Free tier resource quota.

Validate the templates without deploying:

```bash
az bicep build --file infra/main.bicep
for environment in dev staging prod; do
  az bicep build-params --file "infra/$environment.bicepparam"
done
```

### Identity and telemetry

The Bicep template creates a custom Azure role whose assignable scope is the environment resource group, then assigns it to the App Service identity on the individual Web PubSub resource. The role grants three data actions:

- `Microsoft.SignalRService/WebPubSub/clientConnection/generateToken/action`
- `Microsoft.SignalRService/WebPubSub/clientConnection/write`
- `Microsoft.SignalRService/WebPubSub/group/send/action`

See [Azure RBAC Web PubSub permissions](https://learn.microsoft.com/en-us/azure/role-based-access-control/permissions/web-and-mobile) and [managed identity authorization](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-authorize-from-managed-identity).

Application Insights is connected to the backend through code-based Azure Monitor OpenTelemetry instrumentation enabled by the deployed `APPLICATIONINSIGHTS_CONNECTION_STRING` setting. Log Analytics retains telemetry for 30 days. The broker diagnostic setting collects connectivity logs, messaging logs and metrics. HTTP request logging on the broker is left disabled because client access URLs carry bearer tokens. See [Azure Web PubSub diagnostic categories](https://learn.microsoft.com/en-us/azure/azure-monitor/reference/supported-logs/microsoft-signalrservice-webpubsub-logs).

The Free broker tier has no unit charge; the Basic B1 App Service plan and telemetry ingestion can incur charges even with a Free broker. Preview costs, quota and supported runtime availability before deployment.

## CI/CD

The promotion path is feature → dev → staging → prod. Pull requests check title, description, branch promotion, .NET restore, format, Release build, xUnit, offline smoke, NuGet vulnerabilities, mobile lint/type-check, Expo Doctor, mobile smoke, iOS and Android bundles, npm audit and Bicep compilation.

The deployment workflow uses GitHub OIDC with `id-token: write` and environment-specific Azure identity variables. Automatic deployment remains disabled; dev, staging and prod entry points use a `.yml.disabled` extension. The reusable deployment also requires the repository variable `ENABLE_AZURE_DEPLOYMENT=true` and the matching branch.

To prepare a future deployment, configure a separate GitHub environment for each target with `AZURE_CLIENT_ID`, `AZURE_TENANT_ID` and `AZURE_SUBSCRIPTION_ID`. Create a federated credential on the deployment identity with:

| Field | Value |
|---|---|
| Issuer | `https://token.actions.githubusercontent.com` |
| Subject | `repo:build-with-tayel/realtime-managed-pubsub:environment:<environment>` |
| Audience | `api://AzureADTokenExchange` |

The deployment identity needs permission to create the subscription-scoped resources and custom role definition, assign the role at the Web PubSub resource and deploy the App Service package. The runtime managed identity holds only the three data-plane permissions listed earlier. See [Azure GitHub OIDC authentication](https://learn.microsoft.com/en-us/azure/developer/github/connect-from-azure-openid-connect).

When intentionally enabled, the workflow verifies the configured .NET runtime against Azure's Linux runtime catalog, runs a subscription what-if, deploys infrastructure, builds mobile bundles against the deployed API URL, publishes and deploys the backend, then runs the managed smoke test. Role assignment propagation can delay negotiation; the managed smoke workflow retries negotiation for up to 30 minutes.

### Smoke verification

Run the offline smoke suite against a local backend:

```bash
DEPLOY_ENVIRONMENT=dev PUBSUB_SMOKE_MODE=local API_BASE_URL=http://127.0.0.1:5066 node scripts/smoke-api.mjs
```

When the API and managed service are deployed, run:

```bash
DEPLOY_ENVIRONMENT=staging PUBSUB_SMOKE_MODE=managed API_BASE_URL=https://<api-host> node scripts/smoke-api.mjs
```

The managed path verifies health, environment-specific documentation, two scoped client access URLs, two WebSocket subscriptions, group-specific events and the final stored snapshot. It reports sanitized outcomes without printing negotiated client URLs or tokens. The offline path checks HTTP state, logging publisher outcome and negotiation fallback. Live Azure what-if and managed delivery require an authorized Azure subscription.
