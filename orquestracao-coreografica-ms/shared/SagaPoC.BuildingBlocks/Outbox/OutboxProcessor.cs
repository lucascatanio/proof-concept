using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SagaPoC.BuildingBlocks.Messaging;

namespace SagaPoC.BuildingBlocks.Outbox;

/// <summary>
/// Lê lotes pendentes de <c>OutboxMessages</c>, publica no broker (com publisher confirm) e marca como processados.
/// Em PostgreSQL usa <c>FOR UPDATE SKIP LOCKED</c>, permitindo várias réplicas do worker sem publicar em dobro.
/// </summary>
public sealed class OutboxProcessor<TDbContext>(
    TDbContext db,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<OutboxProcessor<TDbContext>> logger)
    where TDbContext : DbContext, IHasOutbox
{
    public async Task<int> ProcessBatchAsync(int batchSize, CancellationToken ct)
    {
        await using var tx = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;

        var batch = await LoadPendingAsync(batchSize, ct);
        var published = 0;
        foreach (var message in batch)
        {
            if (!await TryPublishAsync(message, ct))
                break; // preserva a ordem: não publica as seguintes antes desta
            published++;
        }

        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return published;
    }

    private Task<List<OutboxMessage>> LoadPendingAsync(int batchSize, CancellationToken ct) =>
        db.Database.IsNpgsql()
            ? db.OutboxMessages
                .FromSqlRaw("""
                    SELECT * FROM "OutboxMessages"
                    WHERE "ProcessedAt" IS NULL
                    ORDER BY "OccurredAt"
                    LIMIT {0}
                    FOR UPDATE SKIP LOCKED
                    """, batchSize)
                .ToListAsync(ct)
            : db.OutboxMessages
                .Where(x => x.ProcessedAt == null)
                .OrderBy(x => x.OccurredAt)
                .Take(batchSize)
                .ToListAsync(ct);

    private async Task<bool> TryPublishAsync(OutboxMessage message, CancellationToken ct)
    {
        try
        {
            await publisher.PublishAsync(new OutgoingMessage(
                message.Exchange, message.Type, message.Id, message.Type, message.CorrelationId,
                Encoding.UTF8.GetBytes(message.Payload)), ct);
            message.ProcessedAt = clock.GetUtcNow().UtcDateTime;
            logger.LogInformation("[OUTBOX] {Type} ({Id}) publicado em {Exchange}", message.Type, message.Id, message.Exchange);
            return true;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            message.Attempts++;
            message.LastError = ex.Message;
            logger.LogWarning("[OUTBOX] Falha ao publicar {Type} ({Id}): {Error}. Nova tentativa no próximo ciclo.",
                message.Type, message.Id, ex.Message);
            return false;
        }
    }
}
