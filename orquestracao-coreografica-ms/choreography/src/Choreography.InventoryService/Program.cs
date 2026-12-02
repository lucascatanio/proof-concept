using Choreography.Contracts;
using Choreography.InventoryService;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<InventoryDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("chor_inventory")));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<InventoryDbContext>();
builder.Services.AddRabbitConsumer(Queues.InventoryService, c => c
    .Handle<OrderCreated, OrderCreatedHandler>(Exchanges.Events)
    .Handle<PaymentFailed, PaymentFailedHandler>(Exchanges.Events));

var app = builder.Build();
await app.InitializeDatabaseAsync<InventoryDbContext>(InventoryDbContext.SeedAsync);

app.MapGet("/stock", async (InventoryDbContext db) => await db.Products.AsNoTracking().OrderBy(p => p.Sku).ToListAsync());
app.MapGet("/reservations", async (InventoryDbContext db) =>
    await db.Reservations.AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(50).ToListAsync());
app.MapGet("/reservations/{orderId:guid}", async (Guid orderId, InventoryDbContext db) =>
    await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.OrderId == orderId) is { } r ? Results.Ok(r) : Results.NotFound());
app.MapGet("/outbox", async (InventoryDbContext db) =>
    await db.OutboxMessages.AsNoTracking().OrderByDescending(m => m.OccurredAt).Take(50)
        .Select(m => new { m.Id, m.Type, m.CorrelationId, m.OccurredAt, m.ProcessedAt, m.Attempts, m.LastError }).ToListAsync());

app.Run();
