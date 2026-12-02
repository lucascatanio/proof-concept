namespace Choreography.NotificationService.Domain;

/// <summary>Projeção local (OrderId -> contato) alimentada por OrderCreated.</summary>
public sealed class CustomerContact
{
    public Guid OrderId { get; init; }
    public string CustomerId { get; init; } = "";
    public string Email { get; init; } = "";
}
