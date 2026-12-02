using Microsoft.EntityFrameworkCore;

namespace SagaPoC.BuildingBlocks.Outbox;

public static class OutboxModelBuilderExtensions
{
    private const int NameMaxLength = 200;

    public static ModelBuilder ApplyOutboxAndInbox(this ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("OutboxMessages");
            e.HasKey(x => x.Id);
            e.Property(x => x.Exchange).HasMaxLength(NameMaxLength);
            e.Property(x => x.Type).HasMaxLength(NameMaxLength);
            e.HasIndex(x => new { x.ProcessedAt, x.OccurredAt });
        });
        modelBuilder.Entity<InboxMessage>(e =>
        {
            e.ToTable("InboxMessages");
            e.HasKey(x => new { x.MessageId, x.Consumer });
            e.Property(x => x.Consumer).HasMaxLength(NameMaxLength);
            e.Property(x => x.Type).HasMaxLength(NameMaxLength);
        });
        return modelBuilder;
    }
}
