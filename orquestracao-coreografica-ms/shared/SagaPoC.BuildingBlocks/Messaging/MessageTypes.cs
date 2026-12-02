namespace SagaPoC.BuildingBlocks.Messaging;

public static class MessageTypes
{
    /// <summary>Convenção: o "type" da mensagem e a routing key são o nome do tipo CLR (ex.: OrderCreated).</summary>
    public static string NameOf(Type type) => type.Name;
}
