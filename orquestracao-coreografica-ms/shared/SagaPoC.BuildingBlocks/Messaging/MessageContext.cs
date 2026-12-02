namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Metadados de uma mensagem recebida do broker.</summary>
public sealed record MessageContext(Guid MessageId, Guid CorrelationId, string Type, int RetryCount);
