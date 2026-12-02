using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SagaPoC.BuildingBlocks.Hosting;

public static class HostingExtensions
{
    private const int DatabaseInitAttempts = 30;
    private static readonly TimeSpan DatabaseInitRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>Configurações comuns a todos os microsserviços (JSON com enums como string, logs compactos).</summary>
    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder)
    {
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o =>
        {
            o.SingleLine = true;
            o.TimestampFormat = "HH:mm:ss ";
        });
        builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.AddSingleton(TimeProvider.System);
        return builder;
    }

    /// <summary>Connection string <c>ConnectionStrings:Database</c> (no docker-compose: <c>ConnectionStrings__Database</c>).</summary>
    public static string GetDatabaseConnectionString(this WebApplicationBuilder builder) =>
        builder.Configuration.GetConnectionString("Database")
        ?? throw new InvalidOperationException(
            "Connection string 'Database' não configurada. Defina ConnectionStrings__Database (veja docker-compose.yml).");

    /// <summary>Cria o banco/esquema do serviço (EnsureCreated) aguardando o PostgreSQL ficar disponível.</summary>
    public static async Task InitializeDatabaseAsync<TDbContext>(this WebApplication app, Func<TDbContext, Task>? seed = null)
        where TDbContext : DbContext
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DatabaseInitializer");
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = app.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<TDbContext>();
                await db.Database.EnsureCreatedAsync();
                if (seed is not null) await seed(db);
                logger.LogInformation("Banco {Database} pronto", db.Database.GetDbConnection().Database);
                return;
            }
            catch (Exception ex) when (attempt < DatabaseInitAttempts)
            {
                logger.LogWarning("Banco indisponível (tentativa {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(DatabaseInitRetryDelay);
            }
        }
    }
}
