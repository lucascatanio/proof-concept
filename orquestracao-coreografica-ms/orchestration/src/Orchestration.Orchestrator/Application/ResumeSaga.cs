using Microsoft.EntityFrameworkCore;
using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;

namespace Orchestration.Orchestrator.Application;

public enum ResumeOutcome { Resumed, NotFound, NotAwaitingIntervention }

public sealed record ResumeResult(ResumeOutcome Outcome, CheckoutSaga? Saga);

/// <summary>Operação: retoma uma saga em RequiresManualIntervention (ex.: a prefeitura voltou a responder).</summary>
public sealed class ResumeSaga(SagaDbContext db, CheckoutSagaStateMachine machine)
{
    public async Task<ResumeResult> ExecuteAsync(Guid sagaId, CancellationToken ct)
    {
        var saga = await db.Sagas.SingleOrDefaultAsync(s => s.Id == sagaId, ct);
        if (saga is null)
            return new ResumeResult(ResumeOutcome.NotFound, null);
        if (saga.Status != SagaStatus.RequiresManualIntervention)
            return new ResumeResult(ResumeOutcome.NotAwaitingIntervention, saga);

        db.RecordTransition(saga, machine.ResumeManually(saga));
        await db.SaveChangesAsync(ct);
        return new ResumeResult(ResumeOutcome.Resumed, saga);
    }
}
