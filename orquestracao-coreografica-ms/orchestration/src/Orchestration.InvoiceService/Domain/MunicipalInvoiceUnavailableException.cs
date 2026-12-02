namespace Orchestration.InvoiceService.Domain;

public sealed class MunicipalInvoiceUnavailableException(string message) : Exception(message);
