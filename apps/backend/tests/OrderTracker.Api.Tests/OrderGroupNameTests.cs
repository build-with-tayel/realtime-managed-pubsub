using OrderTracker.Services.WebPubSub;

namespace OrderTracker.Api.Tests;

public sealed class OrderGroupNameTests
{
    [Theory]
    [InlineData("ORD-0001", "order:ORD-0001")]
    [InlineData("ORD-0002", "order:ORD-0002")]
    [InlineData("ORD-10000", "order:ORD-10000")]
    [InlineData("ORD-9223372036854775807", "order:ORD-9223372036854775807")]
    public void UsesCanonicalOrderId(string id, string expected)
    {
        Assert.Equal(expected, OrderGroupName.ForOrder(id));
    }

    [Fact]
    public void DifferentOrdersUseDifferentGroups()
    {
        Assert.NotEqual(OrderGroupName.ForOrder("ORD-0001"), OrderGroupName.ForOrder("ORD-0002"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ORD-1")]
    [InlineData("ord-0001")]
    [InlineData("ORD-0001/other")]
    [InlineData("ORD-0001:other")]
    [InlineData("ORD-AAAA")]
    [InlineData("ORD-12345678901234567890")]
    public void RejectsNonCanonicalIds(string id)
    {
        Assert.ThrowsAny<ArgumentException>(() => OrderGroupName.ForOrder(id));
    }
}
