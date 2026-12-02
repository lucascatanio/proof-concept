using Orchestration.Contracts;

namespace Orchestration.Orchestrator.Saga;

/// <summary>Um passo da saga: tipo, compensação (se houver) e como montar o comando a partir do estado.</summary>
public sealed record StepDefinition(
    SagaStep Step,
    StepKind Kind,
    SagaStep? Compensation,
    string Description,
    Func<CheckoutSaga, ISagaMessage> BuildCommand);
