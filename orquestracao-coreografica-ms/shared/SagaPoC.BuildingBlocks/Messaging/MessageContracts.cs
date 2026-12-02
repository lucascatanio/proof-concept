namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Metadados de uma mensagem recebida do broker.</summary>
public sealed record MessageContext(Guid MessageId, Guid CorrelationId, string Type, int RetryCount);

/// <summary>Handler de uma mensagem (comando, resposta ou evento) consumida do RabbitMQ.</summary>
public interface IMessageHandler<in TMessage>
{
    Task HandleAsync(TMessage message, MessageContext context, CancellationToken ct);
}

/// <summary>Mensagem pronta para ser publicada (já serializada).</summary>
public sealed record OutgoingMessage(
    string Exchange,
    string RoutingKey,
    Guid MessageId,
    string Type,
    Guid CorrelationId,
    ReadOnlyMemory<byte> Body,
    IDictionary<string, object?>? Headers = null);

public interface IMessagePublisher
{
    Task PublishAsync(OutgoingMessage message, CancellationToken ct = default);
}

public static class MessageTypes
{
    /// <summary>Convenção: o "type" da mensagem e a routing key são o nome do tipo CLR (ex.: OrderCreated).</summary>
    public static string NameOf(Type type) => type.Name;
}

public static class MessagePublisherExtensions
{
    /// <summary>Publica diretamente no broker (SEM outbox). Use apenas quando o dual write for aceitável/mitigado.</summary>
    public static Task PublishAsync(this IMessagePublisher publisher, string exchange, object message, Guid correlationId, CancellationToken ct = default)
    {
        var type = MessageTypes.NameOf(message.GetType());
        var body = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), Json.Options);
        return publisher.PublishAsync(new OutgoingMessage(exchange, type, Guid.NewGuid(), type, correlationId, body), ct);
    }
}
