using Choreography.Contracts;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.NotificationService;

public enum NotificationKind { OrderConfirmed, OrderCancelled }

/// <summary>Projeção local (OrderId -> contato) alimentada por OrderCreated.</summary>
public sealed class CustomerContact
{
    public Guid OrderId { get; set; }
    public string CustomerId { get; set; } = "";
    public string Email { get; set; } = "";
}

public sealed class Notification
{
    public Guid Id { get; set; }
    public Guid OrderId { get; set; }
    public NotificationKind Kind { get; set; }
    public string Email { get; set; } = "";
    public string Message { get; set; } = "";
    public DateTime SentAt { get; set; }
}

public sealed class NotificationDbContext(DbContextOptions<NotificationDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<CustomerContact> Contacts => Set<CustomerContact>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CustomerContact>(e => { e.ToTable("CustomerContacts"); e.HasKey(x => x.OrderId); });
        modelBuilder.Entity<Notification>(e =>
        {
            e.ToTable("Notifications");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.OrderId, x.Kind }).IsUnique();
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(30);
        });
        modelBuilder.ApplyOutboxAndInbox();
    }
}

public sealed class OrderCreatedHandler(NotificationDbContext db) : IMessageHandler<OrderCreated>
{
    public const string Consumer = "notification-service";

    public async Task HandleAsync(OrderCreated e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, Consumer, ct)) return;
        if (await db.Contacts.FindAsync([e.OrderId], ct) is null)
            db.Contacts.Add(new CustomerContact { OrderId = e.OrderId, CustomerId = e.CustomerId, Email = e.Email });
        await db.SaveChangesAsync(ct);
    }
}

public abstract class NotifyHandler<TEvent>(NotificationDbContext db, ChaosSwitch emailProvider, TimeProvider clock, ILogger logger)
    : IMessageHandler<TEvent> where TEvent : IIntegrationEvent
{
    protected abstract NotificationKind Kind { get; }
    protected abstract string BuildMessage(TEvent e);

    public async Task HandleAsync(TEvent e, MessageContext context, CancellationToken ct)
    {
        if (!await db.TryAcceptInboxAsync(context, OrderCreatedHandler.Consumer, ct)) return;
        if (await db.Notifications.AnyAsync(n => n.OrderId == e.OrderId && n.Kind == Kind, ct)) { await db.SaveChangesAsync(ct); return; }

        var contact = await db.Contacts.FindAsync([e.OrderId], ct)
                      ?? throw new InvalidOperationException($"Contato do pedido {e.OrderId} ainda não recebido");

        if (emailProvider.ShouldFail())
            throw new InvalidOperationException("Provedor de e-mail indisponível"); // => retry pelo broker

        var message = BuildMessage(e);
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), OrderId = e.OrderId, Kind = Kind, Email = contact.Email, Message = message,
            SentAt = clock.GetUtcNow().UtcDateTime,
        });
        await db.SaveChangesAsync(ct);
        logger.LogInformation("[EMAIL] Para: {Email} | {Kind} | {Message}", contact.Email, Kind, message);
    }
}

public sealed class InvoiceIssuedHandler(NotificationDbContext db, ChaosSwitch emailProvider, TimeProvider clock, ILogger<InvoiceIssuedHandler> logger)
    : NotifyHandler<InvoiceIssued>(db, emailProvider, clock, logger)
{
    protected override NotificationKind Kind => NotificationKind.OrderConfirmed;
    protected override string BuildMessage(InvoiceIssued e) => $"Pedido {e.OrderId} confirmado! NF {e.InvoiceNumber}";
}

public sealed class OrderCancelledHandler(NotificationDbContext db, ChaosSwitch emailProvider, TimeProvider clock, ILogger<OrderCancelledHandler> logger)
    : NotifyHandler<OrderCancelled>(db, emailProvider, clock, logger)
{
    protected override NotificationKind Kind => NotificationKind.OrderCancelled;
    protected override string BuildMessage(OrderCancelled e) => $"Seu pedido {e.OrderId} foi cancelado: {e.Reason}";
}
