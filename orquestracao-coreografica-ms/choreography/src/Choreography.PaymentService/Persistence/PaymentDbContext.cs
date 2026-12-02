using Choreography.PaymentService.Domain;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Outbox;

namespace Choreography.PaymentService.Persistence;

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<PendingCharge> PendingCharges => Set<PendingCharge>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PendingCharge>(e =>
        {
            e.ToTable("PendingCharges");
            e.HasKey(x => x.OrderId);
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("Payments");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Ignore(x => x.IsApproved);
        });
        modelBuilder.ApplyOutboxAndInbox();
    }
}
