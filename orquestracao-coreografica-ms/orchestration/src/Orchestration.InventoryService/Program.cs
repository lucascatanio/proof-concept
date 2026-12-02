using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.InventoryService.Handlers;
using Orchestration.InventoryService.Persistence;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<InventoryDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.InventoryService, c => c
    .Handle<ReserveStock, ReserveStockHandler>(Exchanges.Commands)
    .Handle<ReleaseStock, ReleaseStockHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<InventoryDbContext>(InventorySeed.SeedAsync);

app.MapGet("/stock", async (InventoryDbContext db) => await db.Products.AsNoTracking().OrderBy(p => p.Sku).ToListAsync());
app.MapGet("/reservations", async (InventoryDbContext db) =>
    await db.Reservations.AsNoTracking().OrderByDescending(r => r.CreatedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/reservations/{orderId:guid}", async (Guid orderId, InventoryDbContext db) =>
    await db.Reservations.AsNoTracking().SingleOrDefaultAsync(r => r.OrderId == orderId) is { } r ? Results.Ok(r) : Results.NotFound());

app.Run();
