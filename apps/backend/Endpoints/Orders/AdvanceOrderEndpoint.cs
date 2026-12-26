using Microsoft.AspNetCore.Http.HttpResults;
using OrderTracker.Interfaces.Orders;
using OrderTracker.Interfaces.WebPubSub;
using OrderTracker.Models.Orders;
using OrderTracker.Models.WebPubSub;

namespace OrderTracker.Endpoints.Orders;

public static class AdvanceOrderEndpoint
{
    public static IEndpointRouteBuilder MapAdvanceOrderEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/orders/{id}/advance", AdvanceOrder)
            .WithName("AdvanceOrder")
            .WithSummary("Advance an order")
            .WithDescription("Moves an order to its next lifecycle state, increments its version and publishes the new snapshot to the order group. The X-Order-Publish-Status response header reports Published, Logged, Failed or Unchanged.")
            .WithTags("Orders")
            .Produces<Order>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return endpoints;
    }

    private static async Task<Results<Ok<Order>, ProblemHttpResult>> AdvanceOrder(
        string id,
        IOrderStore store,
        IOrderPublisher publisher,
        HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!store.TryAdvance(id, out Order? order, out bool changed) || order is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Order not found",
                detail: $"No order with ID '{id}' exists.");
        }

        // The state change is committed before the publish. Return its snapshot to avoid
        // a failed notification causing the caller to repeat the non-idempotent advance.
        OrderPublishOutcome outcome = changed
            ? await publisher.PublishAsync(order, cancellationToken)
            : OrderPublishOutcome.Unchanged;

        context.Response.Headers["X-Order-Publish-Status"] = outcome.ToString();
        return TypedResults.Ok(order);
    }
}
