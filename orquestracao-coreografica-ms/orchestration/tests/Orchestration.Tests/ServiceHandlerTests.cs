using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Orchestration.Contracts;
using Orchestration.InventoryService.Handlers;
using Orchestration.InventoryService.Persistence;
using Orchestration.InvoiceService.Handlers;
using Orchestration.InvoiceService.Infrastructure;
using Orchestration.InvoiceService.Persistence;
using Orchestration.PaymentService.Domain;
using Orchestration.PaymentService.Handlers;
using Orchestration.PaymentService.Infrastructure;
using Orchestration.PaymentService.Persistence;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Simulation;

namespace Orchestration.Tests;

internal sealed class FakePublisher : IMessagePublisher
{
    public List<(string Exchange, string Type, string Json)> Published { get; } = [];

    public Task PublishAsync(OutgoingMessage message, CancellationToken ct = default)
    {
        Published.Add((message.Exchange, message.Type, System.Text.Encoding.UTF8.GetString(message.Body.Span)));
        return Task.CompletedTask;
    }

    public T Last<T>() => JsonSerializer.Deserialize<T>(Published.Last(p => p.Type == typeof(T).Name).Json, Json.Options)!;
}

/// <summary>Idempotência e compensações nos serviços participantes da orquestração.</summary>
public sealed class ServiceHandlerTests
{
    private static readonly MessageContext Ctx = new(Guid.NewGuid(), Guid.NewGuid(), "test", 0);
    private static readonly IPaymentGateway CardGateway = new FakeCardGateway(new PaymentSimulationOptions());

    private static TDb NewDb<TDb>() where TDb : DbContext =>
        (TDb)Activator.CreateInstance(typeof(TDb),
            new DbContextOptionsBuilder<TDb>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options)!;

    [Fact]
    public async Task Pivot_payment_is_charged_only_once_even_if_command_is_resent()
    {
        var db = NewDb<PaymentDbContext>();
        var publisher = new FakePublisher();
        var handler = new ProcessPaymentHandler(db, publisher, CardGateway, TimeProvider.System, NullLogger<ProcessPaymentHandler>.Instance);
        var cmd = new ProcessPayment(Guid.NewGuid(), Guid.NewGuid(), "cli", 4499.90m, "tok_visa");

        await handler.HandleAsync(cmd, Ctx, default);
        await handler.HandleAsync(cmd, Ctx, default); // reenvio por timeout do orquestrador

        Assert.Single(await db.Payments.ToListAsync());
        Assert.Equal(2, publisher.Published.Count(p => p.Type == nameof(PaymentApproved)));
        Assert.Equal(publisher.Published[0].Json, publisher.Published[1].Json); // mesma resposta
    }

    [Theory]
    [InlineData("tok_declined")]
    [InlineData("tok_insufficient_funds")]
    public async Task Declined_card_replies_payment_failed(string token)
    {
        var db = NewDb<PaymentDbContext>();
        var publisher = new FakePublisher();
        var handler = new ProcessPaymentHandler(db, publisher, CardGateway, TimeProvider.System, NullLogger<ProcessPaymentHandler>.Instance);

        await handler.HandleAsync(new ProcessPayment(Guid.NewGuid(), Guid.NewGuid(), "cli", 100m, token), Ctx, default);

        Assert.Equal(nameof(PaymentFailed), Assert.Single(publisher.Published).Type);
        Assert.Equal(PaymentStatus.Declined, (await db.Payments.SingleAsync()).Status);
    }

    [Fact]
    public async Task Release_stock_compensation_restores_units_and_is_idempotent()
    {
        var db = NewDb<InventoryDbContext>();
        await InventorySeed.SeedAsync(db);
        var publisher = new FakePublisher();
        var reserve = new ReserveStockHandler(db, publisher, TimeProvider.System, NullLogger<ReserveStockHandler>.Instance);
        var release = new ReleaseStockHandler(db, publisher, TimeProvider.System, NullLogger<ReleaseStockHandler>.Instance);
        var sagaId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        await reserve.HandleAsync(new ReserveStock(sagaId, orderId, "PS5", 3), Ctx, default);
        Assert.Equal(7, (await db.Products.FindAsync("PS5"))!.Available);

        await release.HandleAsync(new ReleaseStock(sagaId, orderId), Ctx, default);
        await release.HandleAsync(new ReleaseStock(sagaId, orderId), Ctx, default); // compensação reenviada

        var ps5 = (await db.Products.FindAsync("PS5"))!;
        Assert.Equal(10, ps5.Available);
        Assert.Equal(0, ps5.Reserved);
        Assert.Equal(2, publisher.Published.Count(p => p.Type == nameof(StockReleased)));
    }

    [Fact]
    public async Task Out_of_stock_is_recorded_so_resends_give_the_same_answer()
    {
        var db = NewDb<InventoryDbContext>();
        await InventorySeed.SeedAsync(db);
        var publisher = new FakePublisher();
        var reserve = new ReserveStockHandler(db, publisher, TimeProvider.System, NullLogger<ReserveStockHandler>.Instance);
        var cmd = new ReserveStock(Guid.NewGuid(), Guid.NewGuid(), "SWITCH-2", 1);

        await reserve.HandleAsync(cmd, Ctx, default);
        (await db.Products.FindAsync("SWITCH-2"))!.Restock(50); // estoque chega depois
        await db.SaveChangesAsync();
        await reserve.HandleAsync(cmd, Ctx, default);

        Assert.All(publisher.Published, p => Assert.Equal(nameof(StockOutOfStock), p.Type));
        Assert.Equal(50, (await db.Products.FindAsync("SWITCH-2"))!.Available);
    }

    [Fact]
    public async Task Invoice_failure_only_replies_failed_and_success_on_retry_issues_once()
    {
        var db = NewDb<InvoiceDbContext>();
        var chaos = new ChaosSwitch("prefeitura");
        chaos.Configure(failNext: 2, outage: false);
        var publisher = new FakePublisher();
        var handler = new IssueInvoiceHandler(db, new SimulatedMunicipalInvoiceGateway(chaos, TimeProvider.System), publisher, TimeProvider.System, NullLogger<IssueInvoiceHandler>.Instance);
        var sagaId = Guid.NewGuid();
        var orderId = Guid.NewGuid();

        for (var attempt = 1; attempt <= 4; attempt++)
            await handler.HandleAsync(new IssueInvoice(sagaId, orderId, "cli", "PS5", 1, 4499.90m, attempt), Ctx, default);

        Assert.Equal([nameof(InvoiceFailed), nameof(InvoiceFailed), nameof(InvoiceIssued), nameof(InvoiceIssued)],
            publisher.Published.Select(p => p.Type));
        Assert.Single(await db.Invoices.ToListAsync());
        Assert.Equal(3, await db.Attempts.CountAsync());
        Assert.All(publisher.Published, p => Assert.Equal(Exchanges.Replies, p.Exchange));
    }
}
