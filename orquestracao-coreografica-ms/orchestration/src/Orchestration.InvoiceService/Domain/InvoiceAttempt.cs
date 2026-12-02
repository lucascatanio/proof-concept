namespace Orchestration.InvoiceService.Domain;

/// <summary>Histórico de tentativas de emissão (evidencia a política de retry).</summary>
public sealed class InvoiceAttempt
{
    private InvoiceAttempt() { } // EF Core

    public long Id { get; private set; }
    public Guid OrderId { get; private set; }
    public int Attempt { get; private set; }
    public bool Success { get; private set; }
    public string? Error { get; private set; }
    public DateTime At { get; private set; }

    public static InvoiceAttempt Succeeded(Guid orderId, int attempt, DateTime now) =>
        new() { OrderId = orderId, Attempt = attempt, Success = true, At = now };

    public static InvoiceAttempt Failed(Guid orderId, int attempt, string error, DateTime now) =>
        new() { OrderId = orderId, Attempt = attempt, Success = false, Error = error, At = now };
}
