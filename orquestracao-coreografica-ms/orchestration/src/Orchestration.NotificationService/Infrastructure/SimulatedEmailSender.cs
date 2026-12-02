using Orchestration.Contracts;
using Orchestration.NotificationService.Domain;
using SagaPoC.BuildingBlocks.Simulation;

namespace Orchestration.NotificationService.Infrastructure;

/// <summary>Provedor de e-mail simulado: "envia" para o log e falha conforme o <see cref="ChaosSwitch"/>.</summary>
public sealed class SimulatedEmailSender(ChaosSwitch chaos, ILogger<SimulatedEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string to, NotificationKind kind, string message, CancellationToken ct)
    {
        if (chaos.ShouldFail())
            throw new EmailProviderUnavailableException("Provedor de e-mail indisponível");

        logger.LogInformation("[EMAIL] Para: {Email} | {Kind} | {Message}", to, kind, message);
        return Task.CompletedTask;
    }
}
