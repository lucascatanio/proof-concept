namespace Choreography.InvoiceService.Handlers;

/// <summary>Nome deste serviço como consumidor no Inbox (chave de deduplicação junto com o MessageId).</summary>
internal static class InboxConsumer
{
    public const string Name = "invoice-service";
}
