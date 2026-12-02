using Orchestration.InvoiceService.Domain;
using SagaPoC.BuildingBlocks.Simulation;

namespace Orchestration.InvoiceService.Infrastructure;

/// <summary>Simula o webservice de NFS-e da prefeitura, com falhas controladas via <see cref="ChaosSwitch"/>.</summary>
public sealed class SimulatedMunicipalInvoiceGateway(ChaosSwitch chaos, TimeProvider clock) : IMunicipalInvoiceGateway
{
    public Task<string> IssueAsync(Guid orderId, CancellationToken ct)
    {
        if (chaos.ShouldFail())
            throw new MunicipalInvoiceUnavailableException("Webservice da prefeitura indisponível (HTTP 503)");
        return Task.FromResult($"NFSe-{clock.GetUtcNow():yyyy}-{Random.Shared.Next(100000, 999999)}");
    }
}
