using Choreography.Contracts;
using Choreography.NotificationService;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("email-provider");
builder.Services.AddSingleton(chaos);
builder.Services.AddDbContext<NotificationDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("chor_notification")));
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
        .OrderByDescending(n => n.SentAt).Take(50).ToListAsync());

app.Run();
