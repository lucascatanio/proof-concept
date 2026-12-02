namespace Orchestration.PaymentService.Domain;

/// <summary>Port para a adquirente/PSP. A implementação concreta fica em Infrastructure.</summary>
public interface IPaymentGateway
{
    Task<CardAuthorization> AuthorizeAsync(string cardToken, decimal amount, CancellationToken ct);
}
