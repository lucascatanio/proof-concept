using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Messaging;

namespace SagaPoC.BuildingBlocks.Outbox;

public static class OutboxDbContextExtensions
{
    /// <summary>
    /// Adiciona a mensagem ao Outbox. NÃO publica nada: ela só será persistida quando o chamador
    /// executar <c>SaveChangesAsync</c> — junto (atomicamente) com as demais alterações de negócio.
    /// </summary>
    public static OutboxMessage AddToOutbox(this IHasOutbox db, string exchange, object message, Guid correlationId, DateTime? now = null)
    {
        var entry = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            Exchange = exchange,
            Type = MessageTypes.NameOf(message.GetType()),
            CorrelationId = correlationId,
            Payload = JsonSerializer.Serialize(message, message.GetType(), Json.Options),
            OccurredAt = now ?? DateTime.UtcNow,
        };
        db.OutboxMessages.Add(entry);
        return entry;
    }

    /// <summary>
    /// Registra a mensagem no Inbox (também só é persistido no SaveChanges do handler).
    /// Retorna <c>false</c> se a mensagem já foi processada por este consumidor (duplicata).
    /// A PK (MessageId, Consumer) protege inclusive contra duplicatas concorrentes.
    /// </summary>
    public static async Task<bool> TryAcceptInboxAsync(this IHasOutbox db, MessageContext context, string consumer, CancellationToken ct)
    {
        var alreadyProcessed = await db.InboxMessages
            .AnyAsync(x => x.MessageId == context.MessageId && x.Consumer == consumer, ct);
        if (alreadyProcessed) return false;

        db.InboxMessages.Add(new InboxMessage
        {
            MessageId = context.MessageId,
            Consumer = consumer,
            Type = context.Type,
            ProcessedAt = DateTime.UtcNow,
        });
        return true;
    }
}
