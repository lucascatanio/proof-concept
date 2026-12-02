using Choreography.Contracts;
using Choreography.NotificationService.Domain;
using Choreography.NotificationService.Handlers;
using Choreography.NotificationService.Infrastructure;
using Choreography.NotificationService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Simulation;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("email-provider");
builder.Services.AddSingleton(chaos);
builder.Services.AddSingleton<IEmailSender, SimulatedEmailSender>();
builder.Services.AddDbContext<NotificationDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.NotificationService, c => c
    .Handle<OrderCreated, OrderCreatedHandler>(Exchanges.Events)
    .Handle<InvoiceIssued, InvoiceIssuedHandler>(Exchanges.Events)
    .Handle<OrderCancelled, OrderCancelledHandler>(Exchanges.Events));

var app = builder.Build();
await app.InitializeDatabaseAsync<NotificationDbContext>();

app.MapChaosEndpoints("/chaos/email", chaos);
app.MapDeadLetterReplay(Queues.NotificationService);
app.MapGet("/notifications", async (Guid? orderId, NotificationDbContext db) =>
    await db.Notifications.AsNoTracking()
        .Where(n => orderId == null || n.OrderId == orderId)
        .OrderByDescending(n => n.SentAt).Take(Pagination.DefaultPageSize).ToListAsync());

app.Run();
