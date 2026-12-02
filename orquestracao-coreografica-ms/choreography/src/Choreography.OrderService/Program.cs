using Choreography.Contracts;
using Choreography.OrderService;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<OrderDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("chor_order")));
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
    if (request.Quantity <= 0 || request.Amount <= 0)
        return Results.BadRequest(new { error = "quantity e amount devem ser positivos" });

    var order = await placeOrder.ExecuteAsync(request, ct);
    return Results.Accepted($"/orders/{order.Id}", new { orderId = order.Id, status = order.Status, statusUrl = $"/orders/{order.Id}" });
});

app.MapGet("/orders", async (OrderDbContext db) =>
    await db.Orders.AsNoTracking().OrderByDescending(o => o.CreatedAt).Take(50).ToListAsync());
app.MapGet("/orders/{id:guid}", async (Guid id, OrderDbContext db) =>
    await db.Orders.FindAsync(id) is { } order ? Results.Ok(order) : Results.NotFound());

// Inspeção do Outbox (didático): veja eventos pendentes/publicados.
app.MapGet("/outbox", async (OrderDbContext db) =>
    await db.OutboxMessages.AsNoTracking().OrderByDescending(m => m.OccurredAt).Take(50)
        .Select(m => new { m.Id, m.Type, m.CorrelationId, m.OccurredAt, m.ProcessedAt, m.Attempts, m.LastError }).ToListAsync());

app.Run();
