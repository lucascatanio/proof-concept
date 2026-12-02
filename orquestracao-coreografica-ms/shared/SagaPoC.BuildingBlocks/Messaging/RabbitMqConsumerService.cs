using System.Text;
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
    private const string RetryHeader = "x-retry-count";
    private const string ErrorHeader = "x-last-error";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var conn = await connection.GetAsync(stoppingToken);
        var channel = await conn.CreateChannelAsync(cancellationToken: stoppingToken);
        await channel.BasicQosAsync(0, definition.Prefetch, false, stoppingToken);

        await channel.QueueDeclareAsync(definition.Queue, durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(definition.RetryQueue, durable: true, exclusive: false, autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = (int)definition.RetryDelay.TotalMilliseconds,
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = definition.Queue,
            }, cancellationToken: stoppingToken);
        await channel.QueueDeclareAsync(definition.DeadLetterQueue, durable: true, exclusive: false, autoDelete: false, cancellationToken: stoppingToken);

        foreach (var (exchange, routingKey) in definition.Bindings.Distinct())
        {
            await channel.ExchangeDeclareAsync(exchange, ExchangeType.Topic, durable: true, cancellationToken: stoppingToken);
            await channel.QueueBindAsync(definition.Queue, exchange, routingKey, cancellationToken: stoppingToken);
        }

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
        var type = props.Type ?? "";
        var messageId = Guid.TryParse(props.MessageId, out var mid) ? mid : Guid.NewGuid();
        var correlationId = Guid.TryParse(props.CorrelationId, out var cid) ? cid : Guid.Empty;
        var retryCount = ReadInt(props.Headers, RetryHeader);
        var body = ea.Body.ToArray(); // o buffer do driver só é válido durante o callback

        if (!definition.Dispatchers.TryGetValue(type, out var dispatch))
        {
            logger.LogWarning("Mensagem {Type} sem handler em {Queue}; descartada", type, definition.Queue);
            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            return;
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            await dispatch(scope.ServiceProvider, body, new MessageContext(messageId, correlationId, type, retryCount), ct);
            await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            var next = retryCount + 1;
            var target = next > definition.MaxRetries ? definition.DeadLetterQueue : definition.RetryQueue;
            if (target == definition.DeadLetterQueue)
                logger.LogError(ex, "{Type} ({MessageId}) falhou {Count}x; enviado para DLQ {Dlq}", type, messageId, retryCount, target);
            else
                logger.LogWarning("{Type} ({MessageId}) falhou: {Error}. Retry {Next}/{Max} em {Delay}s",
                    type, messageId, ex.Message, next, definition.MaxRetries, definition.RetryDelay.TotalSeconds);

            try
            {
                var headers = props.Headers is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(props.Headers);
                headers[RetryHeader] = next;
                headers[ErrorHeader] = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                // Exchange default ("") + routing key = nome da fila => entrega direta na fila de retry/DLQ
                await publisher.PublishAsync(new OutgoingMessage("", target, messageId, type, correlationId, body, headers), ct);
                await channel.BasicAckAsync(ea.DeliveryTag, false, ct);
            }
            catch (Exception publishEx)
            {
                logger.LogError(publishEx, "Falha ao agendar retry; mensagem será reenfileirada");
                await channel.BasicNackAsync(ea.DeliveryTag, false, requeue: true, ct);
            }
        }
    }

    private static int ReadInt(IDictionary<string, object?>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var value) || value is null) return 0;
        return value switch
        {
            int i => i,
            long l => (int)l,
            byte[] b when int.TryParse(Encoding.UTF8.GetString(b), out var parsed) => parsed,
            _ => 0,
        };
    }
}
