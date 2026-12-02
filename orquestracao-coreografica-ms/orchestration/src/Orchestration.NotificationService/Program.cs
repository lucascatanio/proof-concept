using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.NotificationService;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("email-provider");
builder.Services.AddSingleton(chaos);
builder.Services.AddDbContext<NotificationDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("orch_notification")));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.NotificationService, c => c
    .Handle<SendNotification, SendNotificationHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<NotificationDbContext>();

app.MapChaosEndpoints("/chaos/email", chaos);
app.MapGet("/notifications", async (Guid? orderId, NotificationDbContext db) =>
    await db.Notifications.AsNoTracking()
        .Where(n => orderId == null || n.OrderId == orderId)
        .OrderByDescending(n => n.SentAt).Take(50).ToListAsync());

app.Run();
