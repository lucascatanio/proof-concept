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
        var dlq = $"{queue}.dlq";
        var moved = 0;

        while (await channel.BasicGetAsync(dlq, autoAck: false, ct) is { } result)
        {
            var props = result.BasicProperties;
            var headers = props.Headers is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(props.Headers);
            headers["x-retry-count"] = 0;
            await publisher.PublishAsync(new OutgoingMessage("", queue,
                Guid.TryParse(props.MessageId, out var mid) ? mid : Guid.NewGuid(),
                props.Type ?? "",
                Guid.TryParse(props.CorrelationId, out var cid) ? cid : Guid.Empty,
                result.Body.ToArray(), headers), ct);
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
