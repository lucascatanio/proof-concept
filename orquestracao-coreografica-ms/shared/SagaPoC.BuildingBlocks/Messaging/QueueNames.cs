namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Convenção de nomes das filas auxiliares de cada fila de consumo.</summary>
public static class QueueNames
{
    public static string Retry(string queue) => $"{queue}.retry";
    public static string DeadLetter(string queue) => $"{queue}.dlq";
}
