using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.PaymentService.Domain;
using Orchestration.PaymentService.Handlers;
using Orchestration.PaymentService.Infrastructure;
using Orchestration.PaymentService.Persistence;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var simulation = new PaymentSimulationOptions();
builder.Configuration.GetSection("Simulation").Bind(simulation);
builder.Services.AddSingleton(simulation);
builder.Services.AddSingleton<IPaymentGateway, FakeCardGateway>();

builder.Services.AddDbContext<PaymentDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.PaymentService, c => c
    .Handle<ProcessPayment, ProcessPaymentHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<PaymentDbContext>();

app.MapGet("/payments", async (PaymentDbContext db) =>
    await db.Payments.AsNoTracking().OrderByDescending(p => p.CreatedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/payments/{orderId:guid}", async (Guid orderId, PaymentDbContext db) =>
    await db.Payments.AsNoTracking().SingleOrDefaultAsync(p => p.OrderId == orderId) is { } p ? Results.Ok(p) : Results.NotFound());

app.Run();
