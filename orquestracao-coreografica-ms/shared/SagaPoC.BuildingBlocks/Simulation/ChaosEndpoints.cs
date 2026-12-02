using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace SagaPoC.BuildingBlocks.Simulation;

public static class ChaosEndpoints
{
    /// <summary>
    /// POST {path} {"failNext": 3}  => as próximas 3 chamadas à dependência falham;
    /// POST {path} {"outage": true} => indisponibilidade contínua; DELETE {path} => normaliza.
    /// </summary>
    public static IEndpointRouteBuilder MapChaosEndpoints(this IEndpointRouteBuilder app, string path, ChaosSwitch chaos)
    {
        app.MapGet(path, () => Status(chaos));
        app.MapPost(path, (ChaosRequest request) =>
        {
            chaos.Configure(request.FailNext, request.Outage);
            return Status(chaos);
        });
        app.MapDelete(path, () =>
        {
            chaos.Reset();
            return Status(chaos);
        });
        return app;
    }

    private static IResult Status(ChaosSwitch chaos) =>
        Results.Ok(new { chaos.DependencyName, chaos.FailNext, chaos.Outage });
}
