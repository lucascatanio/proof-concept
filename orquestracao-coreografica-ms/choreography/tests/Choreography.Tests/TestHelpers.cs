using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.Tests;

internal static class TestDb
{
    public static TDb New<TDb>(string? name = null) where TDb : DbContext =>
        (TDb)Activator.CreateInstance(typeof(TDb),
            new DbContextOptionsBuilder<TDb>()
                .UseInMemoryDatabase(name ?? Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options)!;

    public static MessageContext Ctx(string type = "test", Guid? messageId = null, int retry = 0) =>
        new(messageId ?? Guid.NewGuid(), Guid.NewGuid(), type, retry);

    public static List<T> OutboxOf<T>(this IHasOutbox db) =>
        db.OutboxMessages.Where(m => m.Type == typeof(T).Name).AsEnumerable()
            .Select(m => JsonSerializer.Deserialize<T>(m.Payload, Json.Options)!).ToList();
}

internal sealed class FakePublisher : IMessagePublisher
{
    public bool Fail { get; set; }
    public List<OutgoingMessage> Published { get; } = [];

    public Task PublishAsync(OutgoingMessage message, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("broker fora do ar");
        Published.Add(message);
        return Task.CompletedTask;
    }
}
