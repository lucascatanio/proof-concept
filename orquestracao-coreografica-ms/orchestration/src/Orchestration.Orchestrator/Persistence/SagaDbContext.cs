using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.Orchestrator.Saga;
using SagaPoC.BuildingBlocks.Outbox;

namespace Orchestration.Orchestrator.Persistence;

/// <summary>Banco PRÓPRIO do orquestrador: estado das sagas + linha do tempo + outbox de comandos.</summary>
public sealed class SagaDbContext(DbContextOptions<SagaDbContext> options) : DbContext(options), IHasOutbox
{
    public DbSet<CheckoutSaga> Sagas => Set<CheckoutSaga>();
    public DbSet<SagaLogEntry> SagaLog => Set<SagaLogEntry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<InboxMessage> InboxMessages => Set<InboxMessage>();

    /// <summary>
    /// Registra uma transição da saga: grava os comandos no Outbox e incrementa o token de concorrência.
    /// Nada é persistido até o <c>SaveChangesAsync</c> do chamador — estado + comandos num único commit.
    /// </summary>
    public void RecordTransition(CheckoutSaga saga, IEnumerable<ISagaMessage> commands)
    {
        foreach (var command in commands)
            this.AddToOutbox(Exchanges.Commands, command, saga.Id);
        saga.Version++;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CheckoutSaga>(e =>
        {
            e.ToTable("Sagas");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.OrderId).IsUnique();
            e.HasIndex(x => new { x.Status, x.NextRetryAt });
            e.Property(x => x.Status).HasConversion<string>().HasMaxLength(40);
            e.Property(x => x.CurrentStep).HasConversion<string>().HasMaxLength(40);
            e.Property(x => x.Amount).HasPrecision(18, 2);
            e.Property(x => x.Version).IsConcurrencyToken();
            e.PrimitiveCollection(x => x.CompletedCompensableSteps);
            e.Ignore(x => x.IsTerminal);
            e.HasMany(x => x.Log).WithOne().HasForeignKey(x => x.SagaId);
        });

        modelBuilder.Entity<SagaLogEntry>(e =>
        {
            e.ToTable("SagaLog");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.SagaId, x.At });
        });

        modelBuilder.ApplyOutboxAndInbox();
    }
}
