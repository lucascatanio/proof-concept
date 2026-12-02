using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.InvoiceService;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("prefeitura-nfse");
builder.Services.AddSingleton(chaos);
builder.Services.AddSingleton<PrefeituraGateway>();
builder.Services.AddDbContext<InvoiceDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString("orch_invoice")));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.InvoiceService, c => c
    .Handle<IssueInvoice, IssueInvoiceHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<InvoiceDbContext>();

app.MapChaosEndpoints("/chaos/prefeitura", chaos);
app.MapGet("/invoices", async (InvoiceDbContext db) =>
    await db.Invoices.AsNoTracking().OrderByDescending(i => i.IssuedAt).Take(50).ToListAsync());
app.MapGet("/invoices/{orderId:guid}", async (Guid orderId, InvoiceDbContext db) => Results.Ok(new
{
    invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == orderId),
    attempts = await db.Attempts.AsNoTracking().Where(a => a.OrderId == orderId).OrderBy(a => a.Id).ToListAsync(),
}));

app.Run();
