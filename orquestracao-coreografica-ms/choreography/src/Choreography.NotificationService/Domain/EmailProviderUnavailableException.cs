namespace Choreography.NotificationService.Domain;

public sealed class EmailProviderUnavailableException(string message) : Exception(message);
