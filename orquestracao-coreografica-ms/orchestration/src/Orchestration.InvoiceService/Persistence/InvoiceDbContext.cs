using Microsoft.EntityFrameworkCore;
using Orchestration.InvoiceService.Domain;

namespace Orchestration.InvoiceService.Persistence;

public sealed class InvoiceDbContext(DbContextOptions<InvoiceDbContext> options) : DbContext(options)
{
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceAttempt> Attempts => Set<InvoiceAttempt>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Invoice>(e =>
        {
            e.ToTable("Invoices");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.Property(x => x.Amount).HasPrecision(18, 2);
        });
        modelBuilder.Entity<InvoiceAttempt>(e =>
        {
            e.ToTable("InvoiceAttempts");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId);
        });
    }
}
