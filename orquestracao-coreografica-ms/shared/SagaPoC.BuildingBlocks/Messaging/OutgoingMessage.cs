namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Mensagem pronta para ser publicada (já serializada).</summary>
public sealed record OutgoingMessage(
    string Exchange,
    string RoutingKey,
    Guid MessageId,
    string Type,
    Guid CorrelationId,
    ReadOnlyMemory<byte> Body,
    IDictionary<string, object?>? Headers = null);
