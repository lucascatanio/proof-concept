using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.Orchestrator.Api;
using Orchestration.Orchestrator.Application;
using Orchestration.Orchestrator.Messaging;
using Orchestration.Orchestrator.Persistence;
using Orchestration.Orchestrator.Saga;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

builder.Services.AddDbContext<SagaDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));

var policy = new SagaPolicy();
builder.Configuration.GetSection("Saga").Bind(policy);
builder.Services.AddSingleton(policy);
builder.Services.AddScoped<CheckoutSagaStateMachine>();
builder.Services.AddScoped<StartCheckout>();
builder.Services.AddScoped<ResumeSaga>();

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

app.MapCheckoutEndpoints();

app.Run();
