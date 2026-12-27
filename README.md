# Realtime Azure Web PubSub

Phase 06 of the real-time order tracking educational series explores Azure Web PubSub, a managed WebSocket service. The backend creates and advances orders through ordinary HTTP endpoints and issues short-lived client access URLs for order-specific groups. Each status change is published to its matching group.

Managed publish/subscribe (Pub/Sub) services operate the broker infrastructure and route events from publishers to interested subscribers through topics, channels or groups. Azure Web PubSub, Ably and Pusher focus on live client messaging, while services such as Google Cloud Pub/Sub, AWS SNS and EventBridge support asynchronous service integration. Delivery guarantees, supported transports and retention policies vary by provider and product.

## Real-time series

Follow the same order-tracking demo across eight techniques.

- [01 · Short polling](https://github.com/build-with-tayel/realtime-short-polling/blob/dev/README.md)
- [02 · Long polling](https://github.com/build-with-tayel/realtime-long-polling/blob/dev/README.md)
- [03 · Server-Sent Events](https://github.com/build-with-tayel/realtime-sse/blob/dev/README.md)
- [04 · WebSockets](https://github.com/build-with-tayel/realtime-websockets/blob/dev/README.md)
- [05 · SignalR](https://github.com/build-with-tayel/realtime-signalr/blob/dev/README.md)
- **06 · Azure Web PubSub (current)**
- [07 · gRPC streaming](https://github.com/build-with-tayel/realtime-gRPC/blob/dev/README.md)
- [08 · WebTransport](https://github.com/build-with-tayel/realtime-web-transport/blob/dev/README.md)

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

Read the [architecture decision record](docs/adr-001-use-managed-web-pubsub.md).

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

Treat the client access URL as a bearer credential. Keep it out of application logs and refresh it when reconnecting. The sample validates that the order exists. Production applications should authenticate callers and authorize access to each order before issuing a token. See [client access URL generation](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-generate-client-access-url).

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

### Local demo (without Azure)

1. Start the API without a Web PubSub endpoint and open Swagger. Start the mobile app using the local API URL.
2. Create an order in the app. The card shows Placed, version 0, and the connection badge reports the unavailable managed service while negotiation retries.
3. Advance the order through Swagger. The HTTP response returns the new snapshot with the header `X-Order-Publish-Status: Logged`, and the backend logs the matching order group and version.
4. Check the latest state through `GET /orders/{id}`. Advance to Delivered and execute one extra advance to observe `Unchanged`.
5. Run the mobile client smoke script to exercise versioned events, renewed tokens, reconnect and delivery cleanup with a simulated broker.

### Managed demo (with Azure)

Use an already configured Web PubSub resource and an authorized identity, or intentionally provision the documented infrastructure. Set `WebPubSub__Endpoint` and `WebPubSub__Hub` before starting the backend locally, or use the deployed App Service URL. Configure the mobile API URL to match.

Create two orders in the app, wait for their Connected badges, then advance one order through Swagger. Watch only the matching card update. Finish it and verify its Completed badge while the second remains connected. Finish the second order as well.

### Inspect managed events from the terminal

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

The xUnit suite checks the order lifecycle, safe group naming, group isolation, actual SDK publish and token request contracts with an intercepted HTTP transport, publish failures, scoped negotiation, offline mode and environment-specific Swagger documentation. Live broker delivery requires a configured Azure resource.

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

## Trade-offs and comparison

### Pros

| Advantage | What it means |
|---|---|
| Reduced infrastructure management | The provider operates the broker, manages service updates and offers availability and failover capabilities. Teams spend less time maintaining WebSocket servers, broker clusters and connection-routing infrastructure. |
| Horizontal scaling and elasticity | Managed capacity and supported autoscaling options help absorb changing connection counts and message volumes. Capacity planning, tier limits and scale-out timing still matter. [Azure Web PubSub autoscaling](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-scale-autoscale) |
| Loose coupling and reliability options | Publishers send events to a broker without tracking individual subscribers. Durable messaging services can retain messages for offline consumers and offer acknowledgments, retries and dead-letter handling. Live messaging services such as Azure Web PubSub offer reliable client protocols for temporary disruptions. [Google Cloud Pub/Sub](https://docs.cloud.google.com/pubsub/docs/pubsub-basics) · [Dead-letter topics](https://docs.cloud.google.com/pubsub/docs/dead-letter-topics) · [Azure reliable clients](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/howto-develop-reliable-clients) |
| Faster time to market | Managed authentication integrations, group routing, monitoring, reconnect helpers and regional deployment options can reduce custom engineering. Protocol fallback and ordering guarantees depend on the chosen product. |
| Language-agnostic integration | Web, mobile and backend services can exchange events using supported SDKs and protocols while evolving independently. Azure Web PubSub supports standard WebSocket connections and richer service-specific subprotocols. |

### Cons

| Disadvantage | What it means |
|---|---|
| Usage-based costs | Connection capacity, message size, delivery volume and fan-out can increase the bill considerably. Azure Web PubSub charges paid capacity and meters outbound messages in 2 KB increments. [Billing model](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/concept-billing-model) |
| Vendor lock-in | Provider-specific SDKs, authorization, group or topic routing, quotas and delivery semantics make migration more involved. |
| Asynchronous complexity | Depending on the delivery model, messages can be missed, duplicated or reordered. Consumers need idempotent processing, version checks and appropriate recovery logic. End-to-end testing must cover publish failures and reconnections. |
| Additional network latency | Sending events through a remote broker adds a network hop. Durable storage, replication and regional routing can add further delay where applicable. Actual latency depends on the workload and deployment topology. |
| Reduced infrastructure control | Provider limits constrain network tuning, protocol behavior, deployment regions and data residency. Applications depend on the availability of both the broker and their own backend. |

### Connection ownership and application responsibility

| Technique | Connection ownership in these demos | Subscription and event routing | Recovery responsibility |
|---|---|---|---|
| Short polling | Ordinary HTTP requests to the API | Requests per order, every two seconds | Poll again and compare versions |
| Long polling | One held HTTP request per active order | Version-based wait endpoint | Reopen waits and handle timeout |
| SSE | One HTTP event stream per active order on the API | Order-specific server event stream | Reconnect stream and apply newer versions |
| Raw WebSockets | One app-hosted socket per active order | Application-defined subscription and JSON protocol | Application reconnect, subscribe and snapshot |
| SignalR | One app-hosted logical connection per active mobile app | Typed hub methods and order groups | SignalR reconnect, rejoin and snapshot |
| Azure Web PubSub | One managed broker socket per active order | Token-assigned groups and JSON messages | Fresh negotiation, reconnect and snapshot |

With 1,000 clients tracking three orders each, the two-second short-polling example makes about 1,500 HTTP requests/second. The 25-second long-polling example has about 3,000 pending waits and approximately 120 idle completions/second. The raw WebSockets and Web PubSub examples each hold about 3,000 client sockets, while the SignalR example shares 1,000 logical connections across 3,000 group memberships. For Web PubSub, the connections live at the broker, so the API serves order commands, token negotiation and publish requests.

### How this demo handles delivery and recovery

- Azure Web PubSub manages the client sockets and group fan-out. The API owns order state, token negotiation, authorization decisions and publishing.
- The demo uses standard WebSocket JSON messages. A successful publish indicates service acceptance. Clients obtain a fresh access URL and retrieve the latest snapshot after reconnecting, ignoring stale or duplicate versions.
- Azure Web PubSub also supports reliable subprotocols for recovering messages during temporary connection interruptions. Durable replay for offline consumers and guaranteed recovery from failed publishes require additional persistent messaging and application state, such as a durable outbox.
- The publisher and access-service interfaces isolate Azure-specific dependencies from the order model and HTTP commands.

See [Web PubSub client protocols](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/concept-client-protocols), [Web PubSub group concepts](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/key-concepts) and [managed SignalR versus Web PubSub](https://learn.microsoft.com/en-us/azure/azure-signalr/signalr-resource-faq).

### When to use managed Pub/Sub

- Live notifications, dashboards, collaborative applications and large fan-out workloads where a managed WebSocket service simplifies connection operations.
- Asynchronous microservice integration and event-driven workflows where a durable messaging service provides retention and retry semantics.
- Teams that need to ship quickly or serve multiple regions using provider-supported infrastructure.

Consider self-hosted Redis Pub/Sub or [raw WebSockets](https://github.com/build-with-tayel/realtime-websockets/blob/dev/README.md) for custom live messaging, predictable high throughput or tighter control of network latency. Kafka can support durable event streams when retention and replay are required. Compare total operating cost, delivery guarantees and measured latency before choosing managed or self-hosted infrastructure.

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

### Identity and token security

Three identities have separate responsibilities:

| Identity | Credential and scope |
|---|---|
| GitHub deployment identity | OIDC federation with control-plane permissions for provisioning and deployment. |
| App Service runtime identity | Microsoft Entra token through its system-assigned managed identity, scoped to the Web PubSub resource by the custom role. |
| Mobile client | Short-lived WebSocket bearer URL granting initial membership of only its order group. |

Local broker access keys are disabled and anonymous connections are denied. The runtime identity can generate client tokens, authorize client connections and publish group messages. The mobile token has no group join or publish roles. The API derives group names from existing stored order IDs.

The demo has no user authentication or per-user order ownership checks. Before exposing the endpoints publicly, authorize the authenticated caller for every relevant order operation, including negotiation. Token scope limits broker group membership and does not establish whether a human should be allowed to read an order.

Treat the URL as a credential. Keep actual negotiation response bodies out of recordings, source control, logs and telemetry. The five-minute requested lifetime is an upper bound, and the client negotiates fresh access on reconnect. The OpenAPI example uses a redacted placeholder.

### Pricing and cleanup

The Free broker tier has no unit charge. The Basic B1 App Service plan, Application Insights and Log Analytics may still incur charges. Standard Web PubSub uses a paid unit and offers up to 1,000 connections per unit. Azure counts outbound data in 2 KB billing increments, including fan-out to receivers. For example, 10 KB sent to 20 recipients is about 200 KB outbound or 100 billed message units before other traffic. The Free tier includes 20 connections and 20,000 messages/day, so ten users with two active orders each can reach its connection limit.

The three Free-tier environments use three of the five Free units allowed per subscription per region under the documented quota. Review availability, quota, actual usage and regional pricing before deployment. Sources: [Web PubSub pricing](https://azure.microsoft.com/en-us/pricing/details/web-pubsub/), [billing model](https://learn.microsoft.com/en-us/azure/azure-web-pubsub/concept-billing-model), [service limits](https://learn.microsoft.com/en-us/azure/azure-resource-manager/management/azure-subscription-service-limits#azure-web-pubsub-service-limits), [App Service costs](https://learn.microsoft.com/en-us/azure/app-service/overview-manage-costs).

For local demos, stop Metro and the API with Ctrl+C. If a cloud demo was provisioned, stopping the app alone leaves the App Service plan, broker and monitoring resources allocated. After recording, verify the deployment name and subscription, inspect the deployment outputs, and remove the dedicated demo resources when they are no longer needed.

```bash
deployment_name='<your-subscription-deployment-name>'
outputs=$(az deployment sub show --name "$deployment_name" --query properties.outputs -o json)
resource_group=$(jq -er '.resourceGroupName.value' <<< "$outputs")
role_assignment_id=$(jq -er '.publisherRoleAssignmentId.value' <<< "$outputs")
role_definition_id=$(jq -er '.publisherRoleDefinitionId.value' <<< "$outputs")
az resource list --resource-group "$resource_group" --output table
```

The following commands are destructive and intended only for the verified, disposable demo environment. Remove the resource-scoped assignment first, then the custom role definition, then the resource group. The group deletion asks for confirmation.

```bash
az role assignment delete --ids "$role_assignment_id"
az role definition delete --name "${role_definition_id##*/}"
az group delete --name "$resource_group"
```

Review cost reporting afterward, since Azure usage records can arrive after resource deletion.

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

To intentionally enable a target, restore its workflow entry point from `.yml.disabled` to `.yml` and set the repository opt-in variable after configuring the Azure identity. When intentionally enabled, the workflow verifies the configured .NET runtime against Azure's Linux runtime catalog, runs a subscription what-if, deploys infrastructure, builds mobile bundles against the deployed API URL, publishes and deploys the backend, then runs the managed smoke test. Role assignment propagation can delay negotiation; the managed smoke workflow retries negotiation for up to 30 minutes.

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


## Video recording

| Scene | Show |
|---|---|
| Local setup | API terminal, Swagger and the iOS app. Create an order, show the offline broker message and the Logged outcome from an advance. |
| Architecture | Show the API, managed broker and individual order groups. Explain the distinction between backend identity and client access token. |
| Managed setup | With Azure configured, show the service and hub configuration with credentials hidden. |
| Create | Two active mobile orders, each with its own Connected badge. |
| Publish | Advance one order in Swagger and show only that order's progress update, the Published header and the matching publisher log. |
| Recover | Run the mobile smoke script to demonstrate reconnect, fresh negotiation and recovery of a missed snapshot. |
| Complete | Deliver both orders, show Completed badges and close the watcher. |
| Trade-offs | Compare broker-owned connections with in-process SignalR and WebSockets. Explain free capacity, billable hosting and cleanup. |

The managed recording scenes require live Azure access. The local UI, simulated broker smoke tests and intercepted SDK checks are available before provisioning.

## License

[MIT](LICENSE) © 2026 Ahmed Tayel.
