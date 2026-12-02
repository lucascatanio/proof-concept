using Orchestration.PaymentService.Domain;

namespace Orchestration.PaymentService.Infrastructure;

/// <summary>Gateway de pagamento fake. Tokens de teste no estilo dos PSPs reais.</summary>
public sealed class FakeCardGateway(PaymentSimulationOptions simulation) : IPaymentGateway
{
    public const decimal CardLimit = 20_000m;
    public const string DeclinedToken = "tok_declined";
    public const string InsufficientFundsToken = "tok_insufficient_funds";

    public async Task<CardAuthorization> AuthorizeAsync(string cardToken, decimal amount, CancellationToken ct)
    {
        if (simulation.ProcessingDelayMs > 0)
            await Task.Delay(simulation.ProcessingDelayMs, ct);

        return cardToken switch
        {
            DeclinedToken => CardAuthorization.Decline("Cartão recusado pela operadora"),
            InsufficientFundsToken => CardAuthorization.Decline("Saldo insuficiente"),
            _ when amount > CardLimit => CardAuthorization.Decline($"Valor acima do limite do cartão ({CardLimit:C})"),
            _ => CardAuthorization.Approve(),
        };
    }
}
