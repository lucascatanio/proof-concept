using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>
/// Define uma fila de consumo, as mensagens que ela recebe e a política de retry no broker:
/// falha no handler => mensagem vai para "{fila}.retry" (TTL) e volta para a fila;
/// excedeu <see cref="MaxRetries"/> => vai para "{fila}.dlq" (parking lot).
/// </summary>
public sealed class ConsumerDefinition
{
    public required string Queue { get; init; }
    public int MaxRetries { get; set; } = 5;
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(3);
    public ushort Prefetch { get; set; } = 1;

    public string RetryQueue => QueueNames.Retry(Queue);
    public string DeadLetterQueue => QueueNames.DeadLetter(Queue);

    internal List<(string Exchange, string RoutingKey)> Bindings { get; } = [];
    internal List<Type> HandlerTypes { get; } = [];
    internal Dictionary<string, Func<IServiceProvider, ReadOnlyMemory<byte>, MessageContext, CancellationToken, Task>> Dispatchers { get; } = [];

    public ConsumerDefinition Handle<TMessage, THandler>(string exchange)
        where THandler : class, IMessageHandler<TMessage>
    {
        var type = MessageTypes.NameOf(typeof(TMessage));
        Bindings.Add((exchange, type));
        HandlerTypes.Add(typeof(THandler));
        Dispatchers[type] = (sp, body, ctx, ct) =>
        {
            var message = JsonSerializer.Deserialize<TMessage>(body.Span, Json.Options)
                          ?? throw new InvalidOperationException($"Payload inválido para {type}");
            return sp.GetRequiredService<THandler>().HandleAsync(message, ctx, ct);
        };
        return this;
    }
}
