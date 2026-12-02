using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.InvoiceService.Domain;
using Orchestration.InvoiceService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.InvoiceService.Handlers;

/// <summary>
/// TRANSAÇÃO RETENTÁVEL (pós-pivô). Em caso de falha, apenas responde InvoiceFailed:
/// a POLÍTICA de retry (quantas vezes, com qual backoff) é responsabilidade central do orquestrador.
/// </summary>
public sealed class IssueInvoiceHandler(
    InvoiceDbContext db,
    IMunicipalInvoiceGateway municipalGateway,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<IssueInvoiceHandler> logger) : IMessageHandler<IssueInvoice>
{
    public async Task HandleAsync(IssueInvoice cmd, MessageContext context, CancellationToken ct)
    {
        var existing = await db.Invoices.SingleOrDefaultAsync(i => i.OrderId == cmd.OrderId, ct);
        var reply = existing is not null
            ? new InvoiceIssued(cmd.SagaId, cmd.OrderId, existing.Number)
            : await TryIssueAsync(cmd, ct);

        await publisher.PublishAsync(Exchanges.Replies, reply, cmd.SagaId, ct);
    }

    private async Task<ISagaMessage> TryIssueAsync(IssueInvoice cmd, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            var number = await municipalGateway.IssueAsync(cmd.OrderId, ct);
            db.Invoices.Add(Invoice.Issue(cmd.OrderId, number, cmd.CustomerId, cmd.Sku, cmd.Quantity, cmd.Amount, now));
            db.Attempts.Add(InvoiceAttempt.Succeeded(cmd.OrderId, cmd.Attempt, now));
            await db.SaveChangesAsync(ct);
            logger.LogInformation("NF {Number} emitida para {OrderId} (tentativa {Attempt})", number, cmd.OrderId, cmd.Attempt);
            return new InvoiceIssued(cmd.SagaId, cmd.OrderId, number);
        }
        catch (MunicipalInvoiceUnavailableException ex)
        {
            db.Attempts.Add(InvoiceAttempt.Failed(cmd.OrderId, cmd.Attempt, ex.Message, now));
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Falha ao emitir NF de {OrderId} (tentativa {Attempt}): {Error}", cmd.OrderId, cmd.Attempt, ex.Message);
            return new InvoiceFailed(cmd.SagaId, cmd.OrderId, ex.Message);
        }
    }
}
