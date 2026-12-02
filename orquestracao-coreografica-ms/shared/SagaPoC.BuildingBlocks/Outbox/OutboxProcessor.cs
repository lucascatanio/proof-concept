using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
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
        var relational = db.Database.IsRelational();
        await using var tx = relational ? await db.Database.BeginTransactionAsync(ct) : null;

        var batch = db.Database.IsNpgsql()
            ? await db.OutboxMessages
                .FromSqlRaw("""
                    SELECT * FROM "OutboxMessages"
                    WHERE "ProcessedAt" IS NULL
                    ORDER BY "OccurredAt"
                    LIMIT {0}
                    FOR UPDATE SKIP LOCKED
                    """, batchSize)
                .ToListAsync(ct)
            : await db.OutboxMessages
                .Where(x => x.ProcessedAt == null)
                .OrderBy(x => x.OccurredAt)
                .Take(batchSize)
                .ToListAsync(ct);

        var published = 0;
        foreach (var message in batch)
        {
            try
            {
                await publisher.PublishAsync(new OutgoingMessage(
                    message.Exchange, message.Type, message.Id, message.Type, message.CorrelationId,
                    Encoding.UTF8.GetBytes(message.Payload)), ct);
                message.ProcessedAt = clock.GetUtcNow().UtcDateTime;
                published++;
                logger.LogInformation("[OUTBOX] {Type} ({Id}) publicado em {Exchange}", message.Type, message.Id, message.Exchange);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                message.Attempts++;
                message.LastError = ex.Message;
                logger.LogWarning("[OUTBOX] Falha ao publicar {Type} ({Id}): {Error}. Nova tentativa no próximo ciclo.",
                    message.Type, message.Id, ex.Message);
                break; // preserva a ordem: não publica as seguintes antes desta
            }
        }

        await db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);
        return published;
    }
}

public sealed class OutboxPublisherService<TDbContext>(
    IServiceScopeFactory scopeFactory,
    ILogger<OutboxPublisherService<TDbContext>> logger) : BackgroundService
    where TDbContext : DbContext, IHasOutbox
{
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var published = 0;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor<TDbContext>>();
                published = await processor.ProcessBatchAsync(50, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "[OUTBOX] Erro no ciclo de publicação");
            }

            if (published == 0)
            {
                try { await Task.Delay(IdleDelay, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }
    }
}

public static class OutboxServiceCollectionExtensions
{
    public static IServiceCollection AddOutboxPublisher<TDbContext>(this IServiceCollection services)
        where TDbContext : DbContext, IHasOutbox
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<OutboxProcessor<TDbContext>>();
        services.AddHostedService<OutboxPublisherService<TDbContext>>();
        return services;
    }
}
