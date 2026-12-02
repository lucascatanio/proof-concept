namespace Orchestration.InvoiceService.Domain;

/// <summary>Port para o webservice de NFS-e da prefeitura. Retorna o número da nota emitida.</summary>
public interface IMunicipalInvoiceGateway
{
    /// <exception cref="MunicipalInvoiceUnavailableException">O webservice está indisponível.</exception>
    Task<string> IssueAsync(Guid orderId, CancellationToken ct);
}
