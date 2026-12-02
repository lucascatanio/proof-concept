using Orchestration.Contracts;

namespace Orchestration.NotificationService.Domain;

/// <summary>Port para o provedor de e-mail. A implementação concreta fica em Infrastructure.</summary>
public interface IEmailSender
{
    /// <exception cref="EmailProviderUnavailableException">O provedor está indisponível.</exception>
    Task SendAsync(string to, NotificationKind kind, string message, CancellationToken ct);
}
