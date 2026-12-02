using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.PaymentService.Domain;
using Orchestration.PaymentService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.PaymentService.Handlers;

/// <summary>
/// TRANSAÇÃO PIVÔ. Idempotência é crítica aqui: um comando reenviado NUNCA pode cobrar duas vezes.
/// O índice único em OrderId + a verificação prévia garantem isso.
/// </summary>
public sealed class ProcessPaymentHandler(
    PaymentDbContext db,
    IMessagePublisher publisher,
    IPaymentGateway gateway,
    TimeProvider clock,
    ILogger<ProcessPaymentHandler> logger) : IMessageHandler<ProcessPayment>
{
    public async Task HandleAsync(ProcessPayment cmd, MessageContext context, CancellationToken ct)
    {
        var payment = await db.Payments.SingleOrDefaultAsync(p => p.OrderId == cmd.OrderId, ct);
        if (payment is null)
        {
            var authorization = await gateway.AuthorizeAsync(cmd.CardToken, cmd.Amount, ct);
            payment = Payment.Record(cmd.OrderId, cmd.CustomerId, cmd.Amount, authorization, clock.GetUtcNow().UtcDateTime);
            db.Payments.Add(payment);
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Pagamento do pedido {OrderId}: {Status} {Reason}", cmd.OrderId, payment.Status, payment.DeclineReason);
        }
        else
        {
            logger.LogInformation("Pagamento do pedido {OrderId} já processado ({Status}); reenviando resposta sem nova cobrança", cmd.OrderId, payment.Status);
        }

        ISagaMessage reply = payment.IsApproved
            ? new PaymentApproved(cmd.SagaId, cmd.OrderId, payment.Id)
            : new PaymentFailed(cmd.SagaId, cmd.OrderId, payment.DeclineReason ?? "recusado");
        await publisher.PublishAsync(Exchanges.Replies, reply, cmd.SagaId, ct);
    }
}
