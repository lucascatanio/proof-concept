using Microsoft.EntityFrameworkCore;
using Orchestration.PaymentService.Domain;

namespace Orchestration.PaymentService.Persistence;

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options) : DbContext(options)
{
    public DbSet<Payment> Payments => Set<Payment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("Payments");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique(); // no máximo UMA cobrança por pedido
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Ignore(x => x.IsApproved);
        });
}
