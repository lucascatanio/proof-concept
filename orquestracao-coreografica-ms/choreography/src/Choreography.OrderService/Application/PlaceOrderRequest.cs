namespace Choreography.OrderService.Application;

public sealed record PlaceOrderRequest(string CustomerId, string Email, string Sku, int Quantity, decimal Amount, string? CardToken)
{
    /// <summary>Token de teste aprovado pelo gateway fake quando o cliente não informa um.</summary>
    public const string DefaultCardToken = "tok_visa";

    public string CardTokenOrDefault => CardToken ?? DefaultCardToken;

    /// <summary>Retorna a mensagem de erro de validação, ou null se a requisição é válida.</summary>
    public string? Validate() =>
        string.IsNullOrWhiteSpace(CustomerId) || string.IsNullOrWhiteSpace(Email) || string.IsNullOrWhiteSpace(Sku)
            ? "customerId, email e sku são obrigatórios"
            : Quantity <= 0 || Amount <= 0
                ? "quantity e amount devem ser positivos"
                : null;
}
