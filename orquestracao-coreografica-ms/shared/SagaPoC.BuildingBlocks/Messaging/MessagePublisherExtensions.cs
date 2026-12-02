using System.Text.Json;

namespace SagaPoC.BuildingBlocks.Messaging;

public static class MessagePublisherExtensions
{
    /// <summary>Publica diretamente no broker (SEM outbox). Use apenas quando o dual write for aceitável/mitigado.</summary>
    public static Task PublishAsync<TMessage>(this IMessagePublisher publisher, string exchange, TMessage message, Guid correlationId, CancellationToken ct = default)
        where TMessage : class
    {
        var runtimeType = message.GetType(); // serializa o tipo concreto, mesmo quando TMessage é uma interface
        var type = MessageTypes.NameOf(runtimeType);
        var body = JsonSerializer.SerializeToUtf8Bytes(message, runtimeType, Json.Options);
        return publisher.PublishAsync(new OutgoingMessage(exchange, type, Guid.NewGuid(), type, correlationId, body), ct);
    }
}
