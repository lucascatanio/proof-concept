using Choreography.Contracts;
using Choreography.InvoiceService.Domain;
using Choreography.InvoiceService.Handlers;
using Choreography.InvoiceService.Infrastructure;
using Choreography.InvoiceService.Persistence;
using Microsoft.EntityFrameworkCore;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;
using SagaPoC.BuildingBlocks.Simulation;

const int DefaultMaxRetries = 8;
const int DefaultRetryDelaySeconds = 3;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("prefeitura-nfse");
builder.Services.AddSingleton(chaos);
builder.Services.AddSingleton<IMunicipalInvoiceGateway, SimulatedMunicipalInvoiceGateway>();
builder.Services.AddDbContext<InvoiceDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddOutboxPublisher<InvoiceDbContext>();
builder.Services.AddRabbitConsumer(Queues.InvoiceService, c =>
{
    // Política de retry DESCENTRALIZADA: cada consumidor define a sua.
    c.MaxRetries = builder.Configuration.GetValue("Retry:MaxRetries", DefaultMaxRetries);
    c.RetryDelay = TimeSpan.FromSeconds(builder.Configuration.GetValue("Retry:DelaySeconds", DefaultRetryDelaySeconds));
    c.Handle<PaymentApproved, PaymentApprovedHandler>(Exchanges.Events);
});

var app = builder.Build();
await app.InitializeDatabaseAsync<InvoiceDbContext>();

app.MapChaosEndpoints("/chaos/prefeitura", chaos);
app.MapDeadLetterReplay(Queues.InvoiceService);
app.MapGet("/invoices", async (InvoiceDbContext db) =>
    await db.Invoices.AsNoTracking().OrderByDescending(i => i.IssuedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/invoices/{orderId:guid}", async (Guid orderId, InvoiceDbContext db) =>
    await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == orderId) is { } i ? Results.Ok(i) : Results.NotFound());

app.Run();
