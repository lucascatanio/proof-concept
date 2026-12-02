using Choreography.Contracts;
using Choreography.InvoiceService.Domain;
using Choreography.InvoiceService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.InvoiceService.Handlers;

/// <summary>
/// RETENTÁVEL coreografado. Não há orquestrador para decidir retry: a política fica no CONSUMIDOR/BROKER.
/// Se a prefeitura falhar, a exceção sobe, a mensagem vai para "chor.invoice-service.retry" (TTL) e volta;
/// após N falhas vai para a DLQ (parking lot). Em NENHUM caso um evento de compensação é emitido —
/// o pagamento aprovado é preservado.
/// </summary>
public sealed class PaymentApprovedHandler(
    InvoiceDbContext db,
    IMunicipalInvoiceGateway municipalGateway,
    TimeProvider clock,
    ILogger<PaymentApprovedHandler> logger) : IMessageHandler<PaymentApproved>
{
    public async Task HandleAsync(PaymentApproved e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, InboxConsumer.Name, ct)) return;
        if (await db.Invoices.AnyAsync(i => i.OrderId == e.OrderId, ct)) { await db.SaveChangesAsync(ct); return; }

        // Lança MunicipalInvoiceUnavailableException => nada é salvo (nem o Inbox) => a reentrega reprocessa.
        var number = await municipalGateway.IssueAsync(e.OrderId, ct);

        var now = clock.GetUtcNow().UtcDateTime;
        db.Invoices.Add(Invoice.Issue(e.OrderId, number, e.CustomerId, e.Sku, e.Quantity, e.Amount, context.RetryCount, now));
        db.AddToOutbox(Exchanges.Events, new InvoiceIssued(e.OrderId, number), e.OrderId, now);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("NF {Number} emitida para {OrderId} após {Failures} falha(s)", number, e.OrderId, context.RetryCount);
    }
}
