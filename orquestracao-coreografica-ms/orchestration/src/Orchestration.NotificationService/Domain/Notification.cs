using Orchestration.Contracts;

namespace Orchestration.NotificationService.Domain;

/// <summary>Registro de um e-mail enviado (garante no máximo um por pedido e tipo).</summary>
public sealed class Notification
{
    private Notification() { } // EF Core

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public NotificationKind Kind { get; private set; }
    public string Email { get; private set; } = "";
    public string Message { get; private set; } = "";
    public DateTime SentAt { get; private set; }

    public static Notification Sent(Guid orderId, NotificationKind kind, string email, string message, DateTime now) => new()
    {
        Id = Guid.NewGuid(), OrderId = orderId, Kind = kind, Email = email, Message = message, SentAt = now,
    };
}
