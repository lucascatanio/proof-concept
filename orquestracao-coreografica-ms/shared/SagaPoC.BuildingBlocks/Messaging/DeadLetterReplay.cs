using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using RabbitMQ.Client;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>
/// Operação de "redrive": move as mensagens do parking lot ({fila}.dlq) de volta para a fila principal,
/// zerando o contador de retry. Equivalente coreografado ao "resume" manual do orquestrador.
/// </summary>
public static class DeadLetterReplay
{
    public static async Task<int> ReplayAsync(RabbitMqConnection connection, IMessagePublisher publisher, string queue, CancellationToken ct)
    {
        var conn = await connection.GetAsync(ct);
        await using var channel = await conn.CreateChannelAsync(cancellationToken: ct);
        var moved = 0;

        while (await channel.BasicGetAsync(QueueNames.DeadLetter(queue), autoAck: false, ct) is { } result)
        {
            var props = result.BasicProperties;
            var headers = MessageHeaders.CopyOf(props.Headers);
            headers[MessageHeaders.RetryCount] = 0;

            // Exchange default ("") + routing key = nome da fila => entrega direta na fila principal
            await publisher.PublishAsync(new OutgoingMessage(
                Exchange: "",
                RoutingKey: queue,
                MessageId: MessageHeaders.ParseGuidOrNew(props.MessageId),
                Type: props.Type ?? "",
                CorrelationId: MessageHeaders.ParseGuidOrEmpty(props.CorrelationId),
                Body: result.Body.ToArray(),
                Headers: headers), ct);
            await channel.BasicAckAsync(result.DeliveryTag, false, ct);
            moved++;
        }

        return moved;
    }

    public static IEndpointRouteBuilder MapDeadLetterReplay(this IEndpointRouteBuilder app, string queue)
    {
        app.MapPost("/dlq/replay", async (HttpContext http, CancellationToken ct) =>
        {
            var sp = http.RequestServices;
            var moved = await ReplayAsync(sp.GetRequiredService<RabbitMqConnection>(), sp.GetRequiredService<IMessagePublisher>(), queue, ct);
            return Results.Ok(new { queue, replayed = moved });
        });
        return app;
    }
}
