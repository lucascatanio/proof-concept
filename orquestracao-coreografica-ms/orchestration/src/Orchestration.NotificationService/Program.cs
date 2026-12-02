using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.NotificationService.Domain;
using Orchestration.NotificationService.Handlers;
using Orchestration.NotificationService.Infrastructure;
using Orchestration.NotificationService.Persistence;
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
    .Handle<SendNotification, SendNotificationHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<NotificationDbContext>();

app.MapChaosEndpoints("/chaos/email", chaos);
app.MapGet("/notifications", async (Guid? orderId, NotificationDbContext db) =>
    await db.Notifications.AsNoTracking()
        .Where(n => orderId == null || n.OrderId == orderId)
        .OrderByDescending(n => n.SentAt).Take(Pagination.DefaultPageSize).ToListAsync());

app.Run();
