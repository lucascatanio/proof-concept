using Choreography.Contracts;
using Choreography.InvoiceService;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("prefeitura-nfse");
builder.Services.AddSingleton(chaos);
builder.Services.AddSingleton<PrefeituraGateway>();
builder.Services.AddDbContext<InvoiceDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("chor_invoice")));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<InvoiceDbContext>();
builder.Services.AddRabbitConsumer(Queues.InvoiceService, c =>
{
    // Política de retry DESCENTRALIZADA: cada consumidor define a sua.
    c.MaxRetries = builder.Configuration.GetValue("Retry:MaxRetries", 8);
    c.RetryDelay = TimeSpan.FromSeconds(builder.Configuration.GetValue("Retry:DelaySeconds", 3));
    c.Handle<PaymentApproved, PaymentApprovedHandler>(Exchanges.Events);
});

var app = builder.Build();
await app.InitializeDatabaseAsync<InvoiceDbContext>();

app.MapChaosEndpoints("/chaos/prefeitura", chaos);
app.MapDeadLetterReplay(Queues.InvoiceService);
app.MapGet("/invoices", async (InvoiceDbContext db) =>
    await db.Invoices.AsNoTracking().OrderByDescending(i => i.IssuedAt).Take(50).ToListAsync());
app.MapGet("/invoices/{orderId:guid}", async (Guid orderId, InvoiceDbContext db) =>
    await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == orderId) is { } i ? Results.Ok(i) : Results.NotFound());

app.Run();
