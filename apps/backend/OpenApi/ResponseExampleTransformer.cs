using System.Text.Json.Nodes;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;

namespace OrderTracker.OpenApi;

public sealed class ResponseExampleTransformer : IOpenApiOperationTransformer
{
    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken)
    {
        switch (operation.OperationId)
        {
            case "GetHealth":
                SetExample(operation, "200", "application/json", """{"status":"Healthy"}""");
                break;
            case "CreateOrder":
                SetExample(operation, "201", "application/json",
                    """{"id":"ORD-0001","status":"Placed","updatedAt":"2026-12-25T12:00:00Z","version":0}""");
                break;
            case "GetOrder":
            case "AdvanceOrder":
                if (operation.OperationId == "AdvanceOrder")
                {
                    SetHeader(operation, "200", "X-Order-Publish-Status",
                        "Notification outcome: Published, Logged, Failed or Unchanged.");
                }
                SetExample(operation, "200", "application/json",
                    """{"id":"ORD-0001","status":"Preparing","updatedAt":"2026-12-25T12:01:00Z","version":1}""");
                SetExample(operation, "404", "application/problem+json",
                    """{"title":"Order not found","status":404,"detail":"No order with ID 'ORD-9999' exists."}""");
                break;
            case "NegotiateOrder":
                foreach (string status in new[] { "200", "404", "503" })
                {
                    SetHeader(operation, status, "Cache-Control", "Always no-store for credential responses.");
                }
                SetExample(operation, "200", "application/json",
                    """{"url":"wss://example.webpubsub.azure.com/client/hubs/orders?access_token=REDACTED","group":"order:ORD-0001","maxLifetimeSeconds":300}""");
                SetExample(operation, "404", "application/problem+json",
                    """{"title":"Order not found","status":404,"detail":"No order with ID 'ORD-9999' exists."}""");
                SetExample(operation, "503", "application/problem+json",
                    """{"title":"Web PubSub unavailable","status":503,"detail":"Client access cannot be issued until the managed service is configured and reachable."}""");
                break;
        }

        return Task.CompletedTask;
    }

    private static void SetHeader(OpenApiOperation operation, string statusCode, string name, string description)
    {
        if (operation.Responses?.TryGetValue(statusCode, out IOpenApiResponse? response) == true &&
            response is OpenApiResponse concreteResponse)
        {
            concreteResponse.Headers ??= new Dictionary<string, IOpenApiHeader>();
            concreteResponse.Headers[name] = new OpenApiHeader
            {
                Description = description,
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            };
        }
    }

    private static void SetExample(
        OpenApiOperation operation,
        string statusCode,
        string contentType,
        string json)
    {
        if (operation.Responses?.TryGetValue(statusCode, out IOpenApiResponse? response) == true &&
            response.Content?.TryGetValue(contentType, out IOpenApiMediaType? mediaType) == true &&
            mediaType is OpenApiMediaType content)
        {
            content.Example = JsonNode.Parse(json);
        }
    }
}
