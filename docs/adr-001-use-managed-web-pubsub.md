# ADR 001: Use Azure Web PubSub

**Status:** Accepted

## Context

The order tracker needs targeted updates to mobile clients while keeping persistent connection management outside the application server.

## Decision

Use Azure Web PubSub with one connection per active order, scoped initial group membership and short-lived client access URLs. The ASP.NET Core API keeps HTTP order commands and publishes versioned JSON events through the SDK using its managed identity.

## Consequences

The managed broker handles WebSocket connections and group fan-out. The API still owns order state, access authorization, delivery recovery and version checks. Azure quotas, cost and service-specific authentication are additional operational considerations. The local logging publisher supports offline development.
