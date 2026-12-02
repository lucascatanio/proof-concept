using Microsoft.EntityFrameworkCore;
using Orchestration.NotificationService.Domain;

namespace Orchestration.NotificationService.Persistence;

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
