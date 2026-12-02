using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace SagaPoC.BuildingBlocks.Messaging;

/// <summary>Conexão única (por processo) com o RabbitMQ, criada sob demanda e com retry de inicialização.</summary>
public sealed class RabbitMqConnection(IOptions<RabbitMqOptions> options, ILogger<RabbitMqConnection> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private IConnection? _connection;

    public async Task<IConnection> GetAsync(CancellationToken ct)
    {
        if (_connection is not null) return _connection;

        await _lock.WaitAsync(ct);
        try
        {
            return _connection ??= await ConnectWithRetryAsync(options.Value, ct);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<IConnection> ConnectWithRetryAsync(RabbitMqOptions o, CancellationToken ct)
    {
        var factory = new ConnectionFactory
        {
            HostName = o.Host,
            Port = o.Port,
            UserName = o.User,
            Password = o.Password,
            ClientProvidedName = o.ClientName,
            AutomaticRecoveryEnabled = true,
            TopologyRecoveryEnabled = true,
        };

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var connection = await factory.CreateConnectionAsync(ct);
                logger.LogInformation("Conectado ao RabbitMQ em {Host}:{Port}", o.Host, o.Port);
                return connection;
            }
            catch (Exception ex) when (attempt < o.ConnectRetryAttempts && !ct.IsCancellationRequested)
            {
                logger.LogWarning("RabbitMQ indisponível (tentativa {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(o.ConnectRetryDelay, ct);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null) await _connection.DisposeAsync();
    }
}
