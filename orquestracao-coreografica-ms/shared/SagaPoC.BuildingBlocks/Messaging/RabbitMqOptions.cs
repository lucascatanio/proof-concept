namespace SagaPoC.BuildingBlocks.Messaging;

public sealed class RabbitMqOptions
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string User { get; set; } = "guest";
    public string Password { get; set; } = "guest";
    public string ClientName { get; set; } = AppDomain.CurrentDomain.FriendlyName;
}
