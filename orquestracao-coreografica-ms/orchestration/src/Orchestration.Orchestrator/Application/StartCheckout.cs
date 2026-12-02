using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;

namespace Orchestration.Orchestrator.Application;

/// <summary>Inicia o checkout: cria a saga e grava o 1º comando no Outbox na MESMA transação.</summary>
public sealed class StartCheckout(SagaDbContext db, CheckoutSagaStateMachine machine)
{
    public async Task<CheckoutSaga> ExecuteAsync(CheckoutRequest request, CancellationToken ct)
    {
        var saga = new CheckoutSaga
        {
            Id = Guid.NewGuid(),
            OrderId = Guid.NewGuid(),
            CustomerId = request.CustomerId,
            Email = request.Email,
            Sku = request.Sku,
            Quantity = request.Quantity,
            Amount = request.Amount,
            CardToken = request.CardTokenOrDefault,
        };

        db.Sagas.Add(saga);
        db.RecordTransition(saga, machine.Start(saga));
        await db.SaveChangesAsync(ct);
        return saga;
    }
}
