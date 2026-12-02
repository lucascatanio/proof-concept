namespace Orchestration.PaymentService.Domain;

/// <summary>Resultado da autorização do cartão no gateway de pagamento.</summary>
public sealed record CardAuthorization(bool Approved, string? DeclineReason)
{
    public static CardAuthorization Approve() => new(true, null);
    public static CardAuthorization Decline(string reason) => new(false, reason);
}
