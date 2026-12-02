using Choreography.Contracts;
using Choreography.PaymentService.Domain;
using Choreography.PaymentService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.PaymentService.Handlers;

/// <summary>PIVÔ coreografado: cobra quando o estoque foi reservado e publica PaymentApproved/PaymentFailed via Outbox.</summary>
public sealed class StockReservedHandler(
    PaymentDbContext db,
    IPaymentGateway gateway,
    TimeProvider clock,
    ILogger<StockReservedHandler> logger) : IMessageHandler<StockReserved>
{
    public async Task HandleAsync(StockReserved e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;
        if (await db.Payments.AnyAsync(p => p.OrderId == e.OrderId, ct)) { await db.SaveChangesAsync(ct); return; }

        // Consistência eventual: se a projeção ainda não chegou, falha => broker re-tenta mais tarde.
        var charge = await db.PendingCharges.FindAsync([e.OrderId], ct)
                     ?? throw new ProjectionNotReadyException($"Dados de cobrança do pedido {e.OrderId} ainda não recebidos");

        var authorization = await gateway.AuthorizeAsync(charge.CardToken, charge.Amount, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var payment = Payment.Record(e.OrderId, charge.CustomerId, charge.Amount, authorization, now);
        db.Payments.Add(payment);

        IIntegrationEvent outcome = payment.IsApproved
            ? new PaymentApproved(e.OrderId, payment.Id, charge.CustomerId, charge.Sku, charge.Quantity, charge.Amount)
            : new PaymentFailed(e.OrderId, payment.DeclineReason ?? "recusado");
        db.AddToOutbox(Exchanges.Events, outcome, e.OrderId, now);

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Pagamento do pedido {OrderId}: {Status} {Reason}", e.OrderId, payment.Status, payment.DeclineReason);
    }
}
