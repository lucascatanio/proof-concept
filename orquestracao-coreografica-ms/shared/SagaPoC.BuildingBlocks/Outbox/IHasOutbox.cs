using Microsoft.EntityFrameworkCore;

namespace SagaPoC.BuildingBlocks.Outbox;

/// <summary>DbContext que possui as tabelas de Outbox e Inbox.</summary>
public interface IHasOutbox
{
    DbSet<OutboxMessage> OutboxMessages { get; }
    DbSet<InboxMessage> InboxMessages { get; }
}
