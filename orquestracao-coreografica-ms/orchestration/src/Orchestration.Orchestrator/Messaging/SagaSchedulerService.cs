using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;
using SagaPoC.BuildingBlocks.Outbox;

namespace Orchestration.Orchestrator.Messaging;

/// <summary>
/// Worker de "tempo" da saga:
///  • dispara retries agendados (backoff exponencial) dos passos retentáveis;
///  • reenvia comandos sem resposta dentro do timeout (recuperação após queda de um serviço).
/// Como o estado está no banco, um restart do orquestrador simplesmente continua daqui.
/// </summary>
public sealed class SagaSchedulerService(
    IServiceScopeFactory scopeFactory,
    SagaPolicy policy,
    TimeProvider clock,
    ILogger<SagaSchedulerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
            catch (Exception ex)
            {
                logger.LogError(ex, "Erro no scheduler de sagas");
            }
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        List<Guid> dueIds;
        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SagaDbContext>();
            var now = clock.GetUtcNow().UtcDateTime;
            var timeoutLimit = now - policy.ReplyTimeout;

            dueIds = await db.Sagas
                .Where(s => s.Status == SagaStatus.Running || s.Status == SagaStatus.Compensating)
                .Where(s => (s.NextRetryAt != null && s.NextRetryAt <= now) ||
                            (s.AwaitingReplySince != null && s.AwaitingReplySince <= timeoutLimit))
                .OrderBy(s => s.UpdatedAt)
                .Select(s => s.Id)
                .Take(50)
                .ToListAsync(ct);
        }

        foreach (var sagaId in dueIds)
            await ProcessAsync(sagaId, ct);
    }

    private async Task ProcessAsync(Guid sagaId, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SagaDbContext>();
        var machine = scope.ServiceProvider.GetRequiredService<CheckoutSagaStateMachine>();

        var saga = await db.Sagas.SingleAsync(s => s.Id == sagaId, ct);
        var commands = saga.NextRetryAt is not null ? machine.OnRetryDue(saga) : machine.OnTimeout(saga);
        if (commands.Count == 0) return;

        foreach (var command in commands)
            db.AddToOutbox(Exchanges.Commands, command, saga.Id);
        saga.Version++;

        try
        {
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Saga {SagaId}: reenviado {Commands} (passo {Step}, tentativa {Attempt})",
                saga.Id, string.Join(", ", commands.Select(c => c.GetType().Name)), saga.CurrentStep, saga.StepAttempts);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Uma resposta chegou ao mesmo tempo e já avançou a saga: descarta esta alteração.
            logger.LogInformation("Saga {SagaId} alterada concorrentemente; scheduler ignora este ciclo", saga.Id);
        }
    }
}
