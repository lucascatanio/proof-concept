using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

namespace Orchestration.NotificationService;

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public NotificationKind Kind { get; set; }
    public string Email { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime SentAt { get; set; }
}

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options)
{
    public DbSet<Notification> Notifications => Set<Notification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Notification>(e =>
        {
            e.ToTable("Notifications");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.OrderId, x.Kind }).IsUnique();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
        });
}

/// <summary>TRANSAÇÃO RETENTÁVEL: falha no provedor de e-mail => NotificationFailed; o orquestrador re-tenta.</summary>
public sealed class SendNotificationHandler(
    NotificationDbContext db,
    ChaosSwitch emailProvider,
    IMessagePublisher publisher,
    TimeProvider clock,
    ILogger<SendNotificationHandler> logger) : IMessageHandler<SendNotification>
{
    public async Task HandleAsync(SendNotification cmd, MessageContext context, CancellationToken ct)
    {
        var alreadySent = await db.Notifications.AnyAsync(n => n.OrderId == cmd.OrderId && n.Kind == cmd.Kind, ct);
        if (!alreadySent)
        {
            if (emailProvider.ShouldFail())
            {
                logger.LogWarning("Provedor de e-mail indisponível para {OrderId} (tentativa {Attempt})", cmd.OrderId, cmd.Attempt);
                await publisher.PublishAsync(Exchanges.Replies, new NotificationFailed(cmd.SagaId, cmd.OrderId, "Provedor de e-mail indisponível"), cmd.SagaId, ct);
                return;
            }

            logger.LogInformation("[EMAIL] Para: {Email} | {Kind} | {Message}", cmd.Email, cmd.Kind, cmd.Message);
            db.Notifications.Add(new Notification
            {
                Id = Guid.NewGuid(), OrderId = cmd.OrderId, Kind = cmd.Kind, Email = cmd.Email, Message = cmd.Message,
                SentAt = clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync(ct);
        }

        await publisher.PublishAsync(Exchanges.Replies, new NotificationSent(cmd.SagaId, cmd.OrderId), cmd.SagaId, ct);
    }
}
