using Azure;
using Azure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using OrderTracker.Contracts.WebPubSub;
using OrderTracker.Interfaces.Orders;
using OrderTracker.Interfaces.WebPubSub;
using OrderTracker.Models.Orders;

namespace OrderTracker.Endpoints.Orders;

public static class NegotiateOrderEndpoint
{
    public static IEndpointRouteBuilder MapNegotiateOrderEndpoint(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/orders/{id}/negotiate", NegotiateOrder)
            .WithName("NegotiateOrder")
            .WithSummary("Negotiate access to an order")
            .WithDescription("Returns a short-lived client access URL for the existing order's group. Treat the URL as a bearer credential.")
            .WithTags("Orders")
            .Produces<OrderAccessResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return endpoints;
    }

    private static async Task<Results<Ok<OrderAccessResponse>, ProblemHttpResult>> NegotiateOrder(
        string id,
        IOrderStore store,
        IOrderAccessService accessService,
        HttpContext context,
        ILogger<IOrderAccessService> logger,
        CancellationToken cancellationToken)
    {
        context.Response.Headers.CacheControl = "no-store";

        if (!store.TryGet(id, out Order? order) || order is null)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status404NotFound,
                title: "Order not found",
                detail: $"No order with ID '{id}' exists.");
        }

        try
        {
            OrderAccessResponse? access = await accessService.CreateAsync(order, cancellationToken);
            return access is null
                ? Unavailable()
                : TypedResults.Ok(access);
        }
        catch (AuthenticationFailedException)
        {
            logger.LogWarning("Web PubSub authentication failed while negotiating order {OrderId}", order.Id);
            return Unavailable();
        }
        catch (RequestFailedException exception)
        {
            logger.LogWarning("Web PubSub negotiation failed for order {OrderId} with status {Status}",
                order.Id, exception.Status);
            return Unavailable();
        }
    }

    private static ProblemHttpResult Unavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        title: "Web PubSub unavailable",
        detail: "Client access cannot be issued until the managed service is configured and reachable.");
}
