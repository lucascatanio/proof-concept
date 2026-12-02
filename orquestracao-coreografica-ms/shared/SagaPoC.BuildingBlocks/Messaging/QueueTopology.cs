using RabbitMQ.Client;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>
/// Declara a topologia de uma fila de consumo: fila principal, fila de retry (TTL que devolve
/// para a principal), DLQ e os bindings com os exchanges (topic) de origem.
/// </summary>
internal static class QueueTopology
{
    public static async Task DeclareAsync(IChannel channel, ConsumerDefinition definition, CancellationToken ct)
    {
        await channel.QueueDeclareAsync(definition.Queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueDeclareAsync(definition.RetryQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = (int)definition.RetryDelay.TotalMilliseconds,
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = definition.Queue,
            }, cancellationToken: ct);
        await channel.QueueDeclareAsync(definition.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);

        foreach (var (exchange, routingKey) in definition.Bindings.Distinct())
        {
            await channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
            await channel.QueueBindAsync(definition.Queue, exchange, routingKey, cancellationToken: ct);
        }
    }
}
