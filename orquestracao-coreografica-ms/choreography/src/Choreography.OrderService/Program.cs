using Choreography.Contracts;
using Choreography.OrderService.Application;
using Choreography.OrderService.Handlers;
using Choreography.OrderService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<OrderDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddScoped<PlaceOrder>();
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<OrderDbContext>();
builder.Services.AddRabbitConsumer(Queues.OrderService, c => c
    .Handle<StockOutOfStock, StockOutOfStockHandler>(Exchanges.Events)
    .Handle<PaymentApproved, PaymentApprovedHandler>(Exchanges.Events)
    .Handle<PaymentFailed, PaymentFailedHandler>(Exchanges.Events)
    .Handle<InvoiceIssued, InvoiceIssuedHandler>(Exchanges.Events));

var app = builder.Build();
await app.InitializeDatabaseAsync<OrderDbContext>();

app.MapPost("/orders", async (PlaceOrderRequest request, PlaceOrder placeOrder, CancellationToken ct) =>
{
    if (request.Validate() is { } error)
        return Results.BadRequest(new { error });

    var order = await placeOrder.ExecuteAsync(request, ct);
    return Results.Accepted($"/orders/{order.Id}", new { orderId = order.Id, status = order.Status, statusUrl = $"/orders/{order.Id}" });
});

app.MapGet("/orders", async (OrderDbContext db) =>
    await db.Orders.AsNoTracking().OrderByDescending(o => o.CreatedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/orders/{id:guid}", async (Guid id, OrderDbContext db) =>
    await db.Orders.FindAsync(id) is { } order ? Results.Ok(order) : Results.NotFound());

// Inspeção do Outbox (didático): veja eventos pendentes/publicados.
app.MapGet("/outbox", async (OrderDbContext db) =>
    await db.OutboxMessages.AsNoTracking().OrderByDescending(m => m.OccurredAt).Take(Pagination.DefaultPageSize)
        .Select(m => new { m.Id, m.Type, m.CorrelationId, m.OccurredAt, m.ProcessedAt, m.Attempts, m.LastError }).ToListAsync());

app.Run();
