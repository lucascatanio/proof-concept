namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Handler de uma mensagem (comando, resposta ou evento) consumida do RabbitMQ.</summary>
public interface IMessageHandler<in TMessage>
{
    Task HandleAsync(TMessage message, MessageContext context, CancellationToken ct);
}
