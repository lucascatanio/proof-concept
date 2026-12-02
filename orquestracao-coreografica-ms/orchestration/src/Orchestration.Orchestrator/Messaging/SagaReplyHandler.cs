using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Orchestration.Orchestrator.Messaging;

/// <summary>
/// Recebe as respostas dos serviços e avança a saga.
/// Atomicidade: novo estado da saga + próximos comandos (Outbox) + registro no Inbox são gravados
/// em UM único SaveChanges. Se o orquestrador cair antes do commit, a mensagem não recebeu ACK e
/// será reentregue; se cair depois, o Outbox publica os comandos quando ele voltar.
/// </summary>
public sealed class SagaReplyHandler<TReply>(
    SagaDbContext db,
    CheckoutSagaStateMachine machine,
    ILogger<SagaReplyHandler<TReply>> logger) : IMessageHandler<TReply>
    where TReply : ISagaMessage
{
    private const string Consumer = "checkout-orchestrator";

    public async Task HandleAsync(TReply reply, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, Consumer, ct))
        {
            logger.LogInformation("Resposta duplicada {Type} ({MessageId}) ignorada", context.Type, context.MessageId);
            return;
        }

        var saga = await db.Sagas.SingleOrDefaultAsync(s => s.Id == reply.SagaId, ct);
        if (saga is null)
        {
            logger.LogWarning("Saga {SagaId} não encontrada para {Type}", reply.SagaId, context.Type);
            await db.SaveChangesAsync(ct);
            return;
        }

        var before = (saga.Status, saga.CurrentStep);
        var commands = machine.Handle(saga, reply);
        foreach (var command in commands)
            db.AddToOutbox(Exchanges.Commands, command, saga.Id);

        saga.Version++;
        await db.SaveChangesAsync(ct); // DbUpdateConcurrencyException => retry pelo consumidor

        logger.LogInformation("Saga {SagaId}: {Reply} | {Before} -> {Status}/{Step} | comandos: [{Commands}]",
            saga.Id, context.Type, before, saga.Status, saga.CurrentStep,
            string.Join(", ", commands.Select(c => c.GetType().Name)));
    }
}
