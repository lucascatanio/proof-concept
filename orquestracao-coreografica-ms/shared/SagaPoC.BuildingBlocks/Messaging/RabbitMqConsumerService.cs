using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace SagaPoC.BuildingBlocks.Messaging;

internal sealed class RabbitMqConsumerService(
    ConsumerDefinition definition,
    RabbitMqConnection connection,
    IMessagePublisher publisher,
    IServiceScopeFactory scopeFactory,
    ILogger<RabbitMqConsumerService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var conn = await connection.GetAsync(stoppingToken);
        var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.BasicQosAsync(0, definition.Prefetch, false, stoppingToken);
        await QueueTopology.DeclareAsync(channel, definition, stoppingToken);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += (_, ea) => OnReceivedAsync(channel, ea, stoppingToken);
        await channel.BasicConsumeAsync(definition.Queue, autoAck: false, consumer, stoppingToken);
        logger.LogInformation("Consumindo fila {Queue} ({Types})", definition.Queue, string.Join(", ", definition.Dispatchers.Keys));

        try { await Task.Delay(Timeout.Infinite, stoppingToken); }
        catch (OperationCanceledException) { /* shutdown */ }
        finally { await channel.DisposeAsync(); }
    }

    private async Task OnReceivedAsync(IChannel channel, BasicDeliverEventArgs ea, CancellationToken ct)
    {
        var props = ea.BasicProperties;
        var context = new MessageContext(
            MessageHeaders.ParseGuidOrNew(props.MessageId),
            MessageHeaders.ParseGuidOrEmpty(props.CorrelationId),
            props.Type ?? "",
            MessageHeaders.ReadInt(props.Headers, MessageHeaders.RetryCount));
        var body = ea.Body.ToArray(); // o buffer do driver só é válido durante o callback

        if (!definition.Dispatchers.TryGetValue(context.Type, out var dispatch))
        {
            logger.LogWarning("Mensagem {Type} sem handler em {Queue}; descartada", context.Type, definition.Queue);
            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await dispatch(scope.ServiceProvider, body, context, ct);
            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            await ScheduleRetryAsync(channel, ea, context, body, ex, ct);
        }
    }

    /// <summary>Falha no handler: reencaminha para a fila de retry ou, esgotadas as tentativas, para a DLQ.</summary>
    private async Task ScheduleRetryAsync(IChannel channel, BasicDeliverEventArgs ea, MessageContext context, byte[] body, Exception error, CancellationToken ct)
    {
        var next = context.RetryCount + 1;
        var exhausted = next > definition.MaxRetries;
        var target = exhausted ? definition.DeadLetterQueue : definition.RetryQueue;

        if (exhausted)
            logger.LogError(error, "{Type} ({MessageId}) falhou {Count}x; enviado para DLQ {Dlq}", context.Type, context.MessageId, context.RetryCount, target);
        else
            logger.LogWarning("{Type} ({MessageId}) falhou: {Error}. Retry {Next}/{Max} em {Delay}s",
                context.Type, context.MessageId, error.Message, next, definition.MaxRetries, definition.RetryDelay.TotalSeconds);

        try
        {
            var headers = MessageHeaders.CopyOf(ea.BasicProperties.Headers);
            headers[MessageHeaders.RetryCount] = next;
            headers[MessageHeaders.LastError] = MessageHeaders.TruncateError(error.Message);
            // Exchange default ("") + routing key = nome da fila => entrega direta na fila de retry/DLQ
            await publisher.PublishAsync(new OutgoingMessage("", target, context.MessageId, context.Type, context.CorrelationId, body, headers), ct);
            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
        }
        catch (Exception publishEx)
        {
            logger.LogError(publishEx, "Falha ao agendar retry; mensagem será reenfileirada");
            await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: true, ct);
        }
    }
}
