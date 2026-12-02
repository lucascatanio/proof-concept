namespace SagaPoC.BuildingBlocks.Messaging;

public interface IMessagePublisher
{
    Task PublishAsync(OutgoingMessage message, CancellationToken ct = default);
}
