using Choreography.InventoryService.Domain;
using Choreography.OrderService.Application;
using Choreography.OrderService.Domain;

namespace Choreography.Tests;

/// <summary>Invariantes das entidades (as regras moram nelas, não nos handlers).</summary>
public sealed class DomainTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static Order NewOrder() => Order.Place("cli-1", "cli@x.com", "PS5", 1, 100m, Now);

    [Fact]
    public void Order_cannot_be_placed_with_invalid_data()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Order.Place("cli-1", "cli@x.com", "PS5", 0, 100m, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => Order.Place("cli-1", "cli@x.com", "PS5", 1, 0m, Now));
        Assert.Throws<ArgumentException>(() => Order.Place("cli-1", " ", "PS5", 1, 100m, Now));
    }

    [Fact]
    public void Paid_order_cannot_be_cancelled()
    {
        var order = NewOrder();
        Assert.True(order.MarkPaid(Guid.NewGuid(), Now));

        Assert.False(order.Cancel("tarde demais", Now));
        Assert.Equal(OrderStatus.Paid, order.Status);
        Assert.Null(order.CancellationReason);
    }

    [Fact]
    public void Cancelled_order_cannot_be_paid()
    {
        var order = NewOrder();
        Assert.True(order.Cancel("sem estoque", Now));

        Assert.False(order.MarkPaid(Guid.NewGuid(), Now));
        Assert.Equal(OrderStatus.Cancelled, order.Status);
    }

    [Fact]
    public void Each_state_change_bumps_the_concurrency_version()
    {
        var order = NewOrder();
        order.MarkPaid(Guid.NewGuid(), Now);
        order.Complete("NFSe-1", Now);
        Assert.Equal(2, order.Version);
    }

    [Fact]
    public void Product_reserve_and_release_keep_stock_consistent()
    {
        var product = new Product("PS5", "PlayStation 5", available: 2);
        var reservation = Reservation.Create(Guid.NewGuid(), product, 2, Now);

        Assert.Throws<InvalidOperationException>(() => product.Reserve(1));
        reservation.Release(product, Now);
        Assert.Equal((2, 0), (product.Available, product.Reserved));
    }

    [Fact]
    public void Place_order_request_validation()
    {
        Assert.NotNull(new PlaceOrderRequest("", "e@x.com", "PS5", 1, 10m, null).Validate());
        Assert.NotNull(new PlaceOrderRequest("c", "e@x.com", "PS5", -1, 10m, null).Validate());
        var valid = new PlaceOrderRequest("c", "e@x.com", "PS5", 1, 10m, null);
        Assert.Null(valid.Validate());
        Assert.Equal(PlaceOrderRequest.DefaultCardToken, valid.CardTokenOrDefault);
    }
}
