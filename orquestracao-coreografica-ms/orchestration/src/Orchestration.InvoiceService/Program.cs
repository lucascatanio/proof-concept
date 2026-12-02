using Microsoft.EntityFrameworkCore;
using Orchestration.Contracts;
using Orchestration.InvoiceService.Domain;
using Orchestration.InvoiceService.Handlers;
using Orchestration.InvoiceService.Infrastructure;
using Orchestration.InvoiceService.Persistence;
using SagaPoC.BuildingBlocks.Hosting;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Simulation;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

var chaos = new ChaosSwitch("prefeitura-nfse");
builder.Services.AddSingleton(chaos);
builder.Services.AddSingleton<IMunicipalInvoiceGateway, SimulatedMunicipalInvoiceGateway>();
builder.Services.AddDbContext<InvoiceDbContext>(o => o.UseNpgsql(builder.GetDatabaseConnectionString()));
builder.Services.AddRabbitMq(builder.Configuration);
builder.Services.AddRabbitConsumer(Queues.InvoiceService, c => c
    .Handle<IssueInvoice, IssueInvoiceHandler>(Exchanges.Commands));

var app = builder.Build();
await app.InitializeDatabaseAsync<InvoiceDbContext>();

app.MapChaosEndpoints("/chaos/prefeitura", chaos);
app.MapGet("/invoices", async (InvoiceDbContext db) =>
    await db.Invoices.AsNoTracking().OrderByDescending(i => i.IssuedAt).Take(Pagination.DefaultPageSize).ToListAsync());
app.MapGet("/invoices/{orderId:guid}", async (Guid orderId, InvoiceDbContext db) => Results.Ok(new
{
    invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.OrderId == orderId),
    attempts = await db.Attempts.AsNoTracking().Where(a => a.OrderId == orderId).OrderBy(a => a.Id).ToListAsync(),
}));

app.Run();
