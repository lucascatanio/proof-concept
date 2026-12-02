using Microsoft.Extensions.Logging;
using RabbitMQ.Client;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>
/// Publicador com <b>publisher confirms</b>: o PublishAsync só retorna quando o broker confirmou a mensagem.
/// Isso é essencial para o Outbox: só marcamos a mensagem como enviada depois do "ack" do broker.
/// </summary>
public sealed class RabbitMqPublisher(RabbitMqConnection connection, ILogger<RabbitMqPublisher> logger) : IMessagePublisher, IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly HashSet<string> _declaredExchanges = [];
    private IChannel? _channel;

    public async Task PublishAsync(OutgoingMessage message, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (_channel is null || _channel.IsClosed)
            {
                var conn = await connection.GetAsync(ct);
                _channel = await conn.CreateChannelAsync(
                    new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true),
                    ct);
                _declaredExchanges.Clear();
            }

            if (message.Exchange.Length > 0 && _declaredExchanges.Add(message.Exchange))
                await _channel.ExchangeDeclareAsync(message.Exchange, ExchangeType.Topic, durable: true, cancellationToken: ct);

            var props = new BasicProperties
            {
                MessageId = message.MessageId.ToString(),
                CorrelationId = message.CorrelationId.ToString(),
                Type = message.Type,
                ContentType = "application/json",
                DeliveryMode = DeliveryModes.Persistent,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds()),
                Headers = message.Headers,
            };

            await _channel.BasicPublishAsync(message.Exchange, message.RoutingKey, mandatory: false, props, message.Body, ct);
            logger.LogDebug("Publicado {Type} em {Exchange}/{RoutingKey}", message.Type, message.Exchange, message.RoutingKey);
        }
        catch
        {
            // Canal possivelmente corrompido: força recriação na próxima publicação.
            if (_channel is not null) { try { await _channel.DisposeAsync(); } catch { /* ignore */ } }
            _channel = null;
            throw;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_channel is not null) await _channel.DisposeAsync();
    }
}
