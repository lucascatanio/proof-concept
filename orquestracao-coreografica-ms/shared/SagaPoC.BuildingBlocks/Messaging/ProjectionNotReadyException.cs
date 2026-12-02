namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>
/// Consistência eventual: a projeção local alimentada por OUTRO evento ainda não chegou.
/// Lançar esta exceção num handler faz o consumidor re-tentar a mensagem mais tarde (fila de retry).
/// </summary>
public sealed class ProjectionNotReadyException(string message) : Exception(message);
