using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.OrderService.Handlers;
using Orchestration.OrderService.Persistence;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<OrderDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.OrderService, c => c
    .Handle<CreateOrder, CreateOrderHandler>(Exchanges.Commands)
    .Handle<CancelOrder, CancelOrderHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<OrderDbContext>();

app.MapGet("/orders", async (OrderDbContext db) =>
    await db.Orders.AsNoTracking().OrderByDescending(o => o.CreatedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/orders/{id:guid}", async (Guid id, OrderDbContext db) =>
    await db.Orders.FindAsync(id) is { } order ? Results.Ok(order) : Results.NotFound());

app.Run();
