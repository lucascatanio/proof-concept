using Orchestration.Contracts;
using Orchestration.InventoryService.Domain;
using Orchestration.Orchestrator.Application;
using Orchestration.Orchestrator.Saga;

namespace Orchestration.Tests;

/// <summary>Invariantes das entidades e da definição da saga.</summary>
public sealed class DomainTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Next_step_is_derived_from_the_forward_steps_order()
    {
        var steps = CheckoutSagaDefinition.ForwardSteps.Select(s => s.Step).ToList();
        for (var i = 0; i < steps.Count - 1; i++)
            Assert.Equal(steps[i + 1], CheckoutSagaDefinition.Next(steps[i]));

        Assert.Equal(SagaStep.Finished, CheckoutSagaDefinition.Next(steps[^1]));
        Assert.Null(CheckoutSagaDefinition.Next(SagaStep.CompensateCancelOrder));
    }

    [Fact]
    public void Every_compensable_step_points_to_a_declared_compensation()
    {
        foreach (var step in CheckoutSagaDefinition.ForwardSteps.Where(s => s.Kind == StepKind.Compensable))
            Assert.Equal(StepKind.Compensation, CheckoutSagaDefinition.Get(step.Compensation!.Value).Kind);
    }

    [Fact]
    public void Every_declared_step_builds_its_command_from_the_saga_state()
    {
        var saga = new CheckoutSaga { Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), CustomerId = "c", Email = "e", Sku = "PS5", Quantity = 1, Amount = 1m, CardToken = "tok" };

        foreach (var step in CheckoutSagaDefinition.ForwardSteps.Concat(CheckoutSagaDefinition.CompensationSteps))
        {
            ISagaMessage command = step.BuildCommand(saga);
            Assert.Equal(saga.Id, command.SagaId);
            Assert.Equal(saga.OrderId, command.OrderId);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => CheckoutSagaDefinition.Get(SagaStep.Finished));
    }

    [Fact]
    public void Product_cannot_reserve_more_than_available_nor_release_more_than_reserved()
    {
        var product = new Product("PS5", "PlayStation 5", available: 2);

        Assert.False(product.CanReserve(3));
        Assert.Throws<InvalidOperationException>(() => product.Reserve(3));

        product.Reserve(2);
        Assert.Throws<InvalidOperationException>(() => product.Release(3));
        Assert.Equal((0, 2), (product.Available, product.Reserved));
    }

    [Fact]
    public void Reservation_moves_units_and_can_only_be_released_once()
    {
        var product = new Product("PS5", "PlayStation 5", available: 10);
        var reservation = Reservation.Create(Guid.NewGuid(), product, 3, Now);
        Assert.Equal((7, 3), (product.Available, product.Reserved));

        reservation.Release(product, Now);
        Assert.Equal((10, 0), (product.Available, product.Reserved));
        Assert.Equal(ReservationStatus.Released, reservation.Status);
        Assert.Throws<InvalidOperationException>(() => reservation.Release(product, Now));
    }

    [Theory]
    [InlineData("", "e@x.com", "PS5", 1, 10)]
    [InlineData("c", "e@x.com", "PS5", 0, 10)]
    [InlineData("c", "e@x.com", "PS5", 1, 0)]
    public void Invalid_checkout_request_is_rejected(string customerId, string email, string sku, int quantity, int amount) =>
        Assert.NotNull(new CheckoutRequest(customerId, email, sku, quantity, amount, null).Validate());

    [Fact]
    public void Valid_checkout_request_uses_default_card_token()
    {
        var request = new CheckoutRequest("c", "e@x.com", "PS5", 1, 10m, null);
        Assert.Null(request.Validate());
        Assert.Equal(CheckoutRequest.DefaultCardToken, request.CardTokenOrDefault);
    }
}
