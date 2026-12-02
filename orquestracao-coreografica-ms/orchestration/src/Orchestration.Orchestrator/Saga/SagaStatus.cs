namespace Orchestration.Orchestrator.Saga;

public enum SagaStatus
{
    Running,
    Compensating,
    Completed,                   // caminho feliz concluído
    Compensated,                 // falhou antes do pivô e todas as compensações foram executadas
    RequiresManualIntervention,  // pós-pivô: tentativas esgotadas. Pagamento NÃO é estornado automaticamente.
}
