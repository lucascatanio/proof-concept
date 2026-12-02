using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.Orchestrator.Messaging;
using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<SagaDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("orch_saga")));

var policy = new SagaPolicy();
builder.Configuration.GetSection("Saga").Bind(policy);
builder.Services.AddSingleton(policy);
builder.Services.AddScoped<CheckoutSagaStateMachine>();

builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<SagaDbContext>();
builder.Services.AddHostedService<SagaSchedulerService>();
builder.Services.AddRabbitConsumer(Queues.Orchestrator, c => c
    .Handle<OrderCreated, SagaReplyHandler<OrderCreated>>(Exchanges.Replies)
    .Handle<OrderCancelled, SagaReplyHandler<OrderCancelled>>(Exchanges.Replies)
    .Handle<StockReserved, SagaReplyHandler<StockReserved>>(Exchanges.Replies)
    .Handle<StockOutOfStock, SagaReplyHandler<StockOutOfStock>>(Exchanges.Replies)
    .Handle<StockReleased, SagaReplyHandler<StockReleased>>(Exchanges.Replies)
    .Handle<PaymentApproved, SagaReplyHandler<PaymentApproved>>(Exchanges.Replies)
    .Handle<PaymentFailed, SagaReplyHandler<PaymentFailed>>(Exchanges.Replies)
    .Handle<InvoiceIssued, SagaReplyHandler<InvoiceIssued>>(Exchanges.Replies)
    .Handle<InvoiceFailed, SagaReplyHandler<InvoiceFailed>>(Exchanges.Replies)
    .Handle<NotificationSent, SagaReplyHandler<NotificationSent>>(Exchanges.Replies)
    .Handle<NotificationFailed, SagaReplyHandler<NotificationFailed>>(Exchanges.Replies));

var app = builder.Build();
await app.InitializeDatabaseAsync<SagaDbContext>();

// Inicia o checkout: cria a saga e grava o 1º comando no Outbox na MESMA transação.
app.MapPost("/checkout", async (CheckoutRequest request, SagaDbContext db, CheckoutSagaStateMachine machine, CancellationToken ct) =>
{
    if (request.Quantity <= 0 || request.Amount <= 0)
        return Results.BadRequest(new { error = "quantity e amount devem ser positivos" });

    var saga = new CheckoutSaga
    {
        Id = Guid.NewGuid(),
        OrderId = Guid.NewGuid(),
        CustomerId = request.CustomerId,
        Email = request.Email,
        Sku = request.Sku,
        Quantity = request.Quantity,
        Amount = request.Amount,
        CardToken = request.CardToken ?? "tok_visa",
    };

    foreach (var command in machine.Start(saga))
        db.AddToOutbox(Exchanges.Commands, command, saga.Id);

    db.Sagas.Add(saga);
    await db.SaveChangesAsync(ct);

    return Results.Accepted($"/sagas/{saga.Id}", new { sagaId = saga.Id, orderId = saga.OrderId, status = saga.Status, statusUrl = $"/sagas/{saga.Id}" });
});

app.MapGet("/sagas/{id:guid}", async (Guid id, SagaDbContext db, CancellationToken ct) =>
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
});

app.MapGet("/sagas", async (SagaDbContext db, CancellationToken ct) =>
    await db.Sagas.AsNoTracking()
        .OrderByDescending(s => s.CreatedAt)
        .Take(50)
        .Select(s => new { s.Id, s.OrderId, s.Status, s.CurrentStep, s.PivotPassed, s.Sku, s.Amount, s.InvoiceNumber, s.FailureReason, s.CreatedAt })
        .ToListAsync(ct));

// Operação: retoma uma saga em RequiresManualIntervention (ex.: a prefeitura voltou a responder).
app.MapPost("/sagas/{id:guid}/resume", async (Guid id, SagaDbContext db, CheckoutSagaStateMachine machine, CancellationToken ct) =>
{
    var saga = await db.Sagas.SingleOrDefaultAsync(s => s.Id == id, ct);
    if (saga is null) return Results.NotFound();
    if (saga.Status != SagaStatus.RequiresManualIntervention)
        return Results.Conflict(new { error = $"Saga está em {saga.Status}" });

    foreach (var command in machine.ResumeManually(saga))
        db.AddToOutbox(Exchanges.Commands, command, saga.Id);
    saga.Version++;
    await db.SaveChangesAsync(ct);
    return Results.Accepted($"/sagas/{saga.Id}", new { saga.Id, saga.Status, saga.CurrentStep });
});

// Documentação viva: a classificação explícita das etapas.
app.MapGet("/saga-definition", () => CheckoutSagaDefinition.ForwardSteps.Select(s => new
{
    s.Step,
    s.Kind,
    s.Compensation,
    s.Description,
}));

app.Run();

public sealed record CheckoutRequest(string CustomerId, string Email, string Sku, int Quantity, decimal Amount, string? CardToken);
