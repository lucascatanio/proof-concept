using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace SagaPoC.BuildingBlocks.Hosting;

public static class HostingExtensions
{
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

    public static string GetDatabaseConnectionString(this WebApplicationBuilder builder, string defaultDatabase) =>
        builder.Configuration.GetConnectionString("Database")
        ?? $"Host=localhost;Port=55432;Database={defaultDatabase};Username=saga;Password=saga";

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
            catch (Exception ex) when (attempt < 30)
            {
                logger.LogWarning("Banco indisponível (tentativa {Attempt}): {Error}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
    }
}

/// <summary>
/// "Chaos switch" em memória para simular indisponibilidade de dependências externas
/// (webservice da prefeitura para NF-e, provedor de e-mail etc.).
/// </summary>
public sealed class ChaosSwitch(string dependencyName)
{
    private int _failNext;
    private volatile bool _outage;

    public string DependencyName { get; } = dependencyName;
    public int FailNext => Volatile.Read(ref _failNext);
    public bool Outage => _outage;

    public void Configure(int failNext, bool outage)
    {
        Interlocked.Exchange(ref _failNext, Math.Max(0, failNext));
        _outage = outage;
    }

    /// <summary>Retorna true se esta chamada deve falhar (consome uma "falha agendada").</summary>
    public bool ShouldFail()
    {
        if (_outage) return true;
        while (true)
        {
            var current = Volatile.Read(ref _failNext);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _failNext, current - 1, current) == current) return true;
        }
    }
}

public sealed record ChaosRequest(int FailNext = 0, bool Outage = false);

public static class ChaosEndpoints
{
    /// <summary>
    /// POST {path} {"failNext": 3}  => as próximas 3 chamadas à dependência falham;
    /// POST {path} {"outage": true} => indisponibilidade contínua; DELETE {path} => normaliza.
    /// </summary>
    public static IEndpointRouteBuilder MapChaosEndpoints(this IEndpointRouteBuilder app, string path, ChaosSwitch chaos)
    {
        app.MapGet(path, () => Results.Ok(new { chaos.DependencyName, chaos.FailNext, chaos.Outage }));
        app.MapPost(path, (ChaosRequest request) =>
        {
            chaos.Configure(request.FailNext, request.Outage);
            return Results.Ok(new { chaos.DependencyName, chaos.FailNext, chaos.Outage });
        });
        app.MapDelete(path, () =>
        {
            chaos.Configure(0, false);
            return Results.Ok(new { chaos.DependencyName, chaos.FailNext, chaos.Outage });
        });
        return app;
    }
}
