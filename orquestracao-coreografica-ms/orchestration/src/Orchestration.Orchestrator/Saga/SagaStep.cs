namespace Orchestration.Orchestrator.Saga;

public enum SagaStep
{
    // Fluxo "para frente"
    CreateOrder,
    ReserveStock,
    ProcessPayment,
    IssueInvoice,
    NotifyCustomer,

    // Fluxo de compensação
    CompensateReleaseStock,
    CompensateCancelOrder,

    Finished,
}
