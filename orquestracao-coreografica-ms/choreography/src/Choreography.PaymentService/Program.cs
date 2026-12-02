using Choreography.Contracts;
using Choreography.PaymentService.Domain;
using Choreography.PaymentService.Handlers;
using Choreography.PaymentService.Infrastructure;
using Choreography.PaymentService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var simulation = new PaymentSimulationOptions();
builder.Configuration.GetSection("Simulation").Bind(simulation);
builder.Services.AddSingleton(simulation);
builder.Services.AddSingleton<IPaymentGateway, FakeCardGateway>();

builder.Services.AddDbContext<PaymentDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<PaymentDbContext>();
builder.Services.AddRabbitConsumer(Queues.PaymentService, c => c
    .Handle<OrderCreated, OrderCreatedHandler>(Exchanges.Events)
    .Handle<StockReserved, StockReservedHandler>(Exchanges.Events));

var app = builder.Build();
await app.InitializeDatabaseAsync<PaymentDbContext>();

app.MapGet("/payments", async (PaymentDbContext db) =>
    await db.Payments.AsNoTracking().OrderByDescending(p => p.CreatedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/payments/{orderId:guid}", async (Guid orderId, PaymentDbContext db) =>
    await db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.OrderId == orderId) is { } p ? Results.Ok(p) : Results.NotFound());

app.Run();
