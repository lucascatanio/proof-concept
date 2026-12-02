using Microsoft.EntityFrameworkCore;
using Orchestration.Orchestrator.Application;
using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;
using SagaPoC.BuildingBlocks.Hosting;

namespace Orchestration.Orchestrator.Api;

/// <summary>Endpoints HTTP do orquestrador. Só traduzem HTTP <-> casos de uso/consultas.</summary>
public static class CheckoutEndpoints
{
    public static IEndpointRouteBuilder MapCheckoutEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/checkout", StartAsync);
        app.MapGet("/sagas/{id:guid}", GetSagaAsync);
        app.MapGet("/sagas", ListSagasAsync);
        app.MapPost("/sagas/{id:guid}/resume", ResumeAsync);

        // Documentação viva: a classificação explícita das etapas.
        app.MapGet("/saga-definition", () =>
            CheckoutSagaDefinition.ForwardSteps.Select(s => new { s.Step, s.Kind, s.Compensation, s.Description }));
        return app;
    }

    private static async Task<IResult> StartAsync(CheckoutRequest request, StartCheckout startCheckout, CancellationToken ct)
    {
        if (request.Validate() is { } error)
            return Results.BadRequest(new { error });

        var saga = await startCheckout.ExecuteAsync(request, ct);
        var statusUrl = $"/sagas/{saga.Id}";
        return Results.Accepted(statusUrl, new { sagaId = saga.Id, orderId = saga.OrderId, status = saga.Status, statusUrl });
    }

    private static async Task<IResult> ResumeAsync(Guid id, ResumeSaga resumeSaga, CancellationToken ct)
    {
        var result = await resumeSaga.ExecuteAsync(id, ct);
        return result.Outcome switch
        {
            ResumeOutcome.NotFound => Results.NotFound(),
            ResumeOutcome.NotAwaitingIntervention => Results.Conflict(new { error = $"Saga está em {result.Saga!.Status}" }),
            _ => Results.Accepted($"/sagas/{id}", new { result.Saga!.Id, result.Saga.Status, result.Saga.CurrentStep }),
        };
    }

    private static async Task<IResult> GetSagaAsync(Guid id, SagaDbContext db, CancellationToken ct)
    {
        var saga = await db.Sagas.AsNoTracking()
            .Include(s => s.Log.OrderBy(l => l.Id))
            .SingleOrDefaultAsync(s => s.Id == id, ct);

        return saga is null ? Results.NotFound() : Results.Ok(new
        {
            saga.Id,
            saga.OrderId,
            saga.Status,
            saga.CurrentStep,
            saga.PivotPassed,
            saga.StepAttempts,
            saga.NextRetryAt,
            saga.CustomerId,
            saga.Sku,
            saga.Quantity,
            saga.Amount,
            saga.ReservationId,
            saga.PaymentId,
            saga.InvoiceNumber,
            saga.FailureReason,
            saga.CreatedAt,
            saga.UpdatedAt,
            timeline = saga.Log.Select(l => new { l.At, l.Step, l.Message }),
        });
    }

    private static async Task<IResult> ListSagasAsync(SagaDbContext db, CancellationToken ct) =>
        Results.Ok(await db.Sagas.AsNoTracking()
            .OrderByDescending(s => s.CreatedAt)
            .Take(Pagination.DefaultPageSize)
            .Select(s => new { s.Id, s.OrderId, s.Status, s.CurrentStep, s.PivotPassed, s.Sku, s.Amount, s.InvoiceNumber, s.FailureReason, s.CreatedAt })
            .ToListAsync(ct));
}
