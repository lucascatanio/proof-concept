using Choreography.NotificationService.Domain;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.NotificationService.Persistence;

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
