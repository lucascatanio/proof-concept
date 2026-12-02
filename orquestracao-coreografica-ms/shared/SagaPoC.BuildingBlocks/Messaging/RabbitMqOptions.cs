namespace SagaPoC.BuildingBlocks.Messaging;

public sealed class RabbitMqOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string User { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string ClientName { get; set; } = AppDomain.CurrentDomain.FriendlyName;

    /// <summary>Tentativas de conexão na inicialização (o broker pode subir depois do serviço).</summary>
    public int ConnectRetryAttempts { get; set; } = 60;
    public TimeSpan ConnectRetryDelay { get; set; } = TimeSpan.FromSeconds(2);
}
