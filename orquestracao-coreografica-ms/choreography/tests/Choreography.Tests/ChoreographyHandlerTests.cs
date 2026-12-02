using Choreography.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using SagaPoC.BuildingBlocks.Messaging;
using SagaPoC.BuildingBlocks.Outbox;
using SagaPoC.BuildingBlocks.Simulation;
using Inventory = Choreography.InventoryService.Handlers;
using InventoryDomain = Choreography.InventoryService.Domain;
using InventoryPersistence = Choreography.InventoryService.Persistence;
using Invoice = Choreography.InvoiceService.Handlers;
using InvoiceDomain = Choreography.InvoiceService.Domain;
using InvoiceInfra = Choreography.InvoiceService.Infrastructure;
using InvoicePersistence = Choreography.InvoiceService.Persistence;
using Order = Choreography.OrderService.Handlers;
using OrderApp = Choreography.OrderService.Application;
using OrderDomain = Choreography.OrderService.Domain;
using OrderPersistence = Choreography.OrderService.Persistence;
using Payment = Choreography.PaymentService.Handlers;
using PaymentDomain = Choreography.PaymentService.Domain;
using PaymentInfra = Choreography.PaymentService.Infrastructure;
using PaymentPersistence = Choreography.PaymentService.Persistence;

namespace Choreography.Tests;

/// <summary>Ações compensatórias e transições de estado na saga coreografada (cada serviço reage a eventos).</summary>
public sealed class ChoreographyHandlerTests
{
    private static readonly TimeProvider Clock = TimeProvider.System;
    private static readonly PaymentDomain.IPaymentGateway CardGateway = new PaymentInfra.FakeCardGateway(new PaymentInfra.PaymentSimulationOptions());

    // ───────────────────────────── OrderService ─────────────────────────────

    private static async Task<(OrderPersistence.OrderDbContext Db, OrderDomain.Order Order)> PlacedOrderAsync()
    {
        var db = TestDb.New<OrderPersistence.OrderDbContext>();
        var order = await new OrderApp.PlaceOrder(db, Clock).ExecuteAsync(
            new OrderApp.PlaceOrderRequest("cli-1", "cli@x.com", "PS5", 1, 4499.90m, "tok_visa"), default);
        return (db, order);
    }

    [Fact]
    public async Task Placing_an_order_writes_order_and_OrderCreated_to_outbox_atomically_without_publishing()
    {
        var (db, order) = await PlacedOrderAsync();

        Assert.Equal(OrderDomain.OrderStatus.Pending, order.Status);
        var evt = Assert.Single(db.OutboxOf<OrderCreated>());
        Assert.Equal(order.Id, evt.OrderId);
        Assert.Equal("tok_visa", evt.CardToken);
        Assert.Null((await db.OutboxMessages.SingleAsync()).ProcessedAt); // ainda NÃO publicado
    }

    [Fact]
    public async Task PaymentFailed_cancels_the_order_and_emits_OrderCancelled()
    {
        var (db, order) = await PlacedOrderAsync();
        var handler = new Order.PaymentFailedHandler(db, Clock, NullLogger<Order.PaymentFailedHandler>.Instance);

        await handler.HandleAsync(new PaymentFailed(order.Id, "Cartão recusado"), TestDb.Ctx(), default);

        var saved = await db.Orders.SingleAsync();
        Assert.Equal(OrderDomain.OrderStatus.Cancelled, saved.Status);
        Assert.Contains("Cartão recusado", saved.CancellationReason);
        Assert.Equal(order.Id, Assert.Single(db.OutboxOf<OrderCancelled>()).OrderId);
    }

    [Fact]
    public async Task StockOutOfStock_cancels_the_order()
    {
        var (db, order) = await PlacedOrderAsync();
        var handler = new Order.StockOutOfStockHandler(db, Clock, NullLogger<Order.StockOutOfStockHandler>.Instance);

        await handler.HandleAsync(new StockOutOfStock(order.Id, "PS5", 1, 0), TestDb.Ctx(), default);

        Assert.Equal(OrderDomain.OrderStatus.Cancelled, (await db.Orders.SingleAsync()).Status);
        Assert.Single(db.OutboxOf<OrderCancelled>());
    }

    [Fact]
    public async Task Order_transitions_Pending_Paid_Completed_and_cannot_be_cancelled_after_payment()
    {
        var (db, order) = await PlacedOrderAsync();

        await new Order.PaymentApprovedHandler(db, Clock, NullLogger<Order.PaymentApprovedHandler>.Instance)
            .HandleAsync(new PaymentApproved(order.Id, Guid.NewGuid(), "cli-1", "PS5", 1, 4499.90m), TestDb.Ctx(), default);
        Assert.Equal(OrderDomain.OrderStatus.Paid, (await db.Orders.SingleAsync()).Status);

        // Um evento de falha "fantasma" após o pivô não pode cancelar um pedido pago.
        await new Order.PaymentFailedHandler(db, Clock, NullLogger<Order.PaymentFailedHandler>.Instance)
            .HandleAsync(new PaymentFailed(order.Id, "atrasado"), TestDb.Ctx(), default);
        Assert.Equal(OrderDomain.OrderStatus.Paid, (await db.Orders.SingleAsync()).Status);
        Assert.Empty(db.OutboxOf<OrderCancelled>());

        await new Order.InvoiceIssuedHandler(db, Clock, NullLogger<Order.InvoiceIssuedHandler>.Instance)
            .HandleAsync(new InvoiceIssued(order.Id, "NFSe-1"), TestDb.Ctx(), default);
        var completed = await db.Orders.SingleAsync();
        Assert.Equal(OrderDomain.OrderStatus.Completed, completed.Status);
        Assert.Equal("NFSe-1", completed.InvoiceNumber);
    }

    [Fact]
    public async Task Duplicate_event_is_processed_once_thanks_to_the_inbox()
    {
        var (db, order) = await PlacedOrderAsync();
        var handler = new Order.PaymentFailedHandler(db, Clock, NullLogger<Order.PaymentFailedHandler>.Instance);
        var ctx = TestDb.Ctx(nameof(PaymentFailed));

        await handler.HandleAsync(new PaymentFailed(order.Id, "x"), ctx, default);
        await handler.HandleAsync(new PaymentFailed(order.Id, "x"), ctx, default); // redelivery do broker

        Assert.Single(db.OutboxOf<OrderCancelled>());
        Assert.Single(await db.InboxMessages.ToListAsync());
    }

    // ───────────────────────────── InventoryService ─────────────────────────────

    private static async Task<InventoryPersistence.InventoryDbContext> InventoryAsync()
    {
        var db = TestDb.New<InventoryPersistence.InventoryDbContext>();
        await InventoryPersistence.InventorySeed.SeedAsync(db);
        return db;
    }

    private static OrderCreated NewOrderCreated(string sku = "PS5", int qty = 2) =>
        new(Guid.NewGuid(), "cli-1", "cli@x.com", sku, qty, 9000m, "tok_visa");

    [Fact]
    public async Task OrderCreated_with_stock_reserves_and_emits_StockReserved_in_the_same_transaction()
    {
        var db = await InventoryAsync();
        var e = NewOrderCreated();

        await new Inventory.OrderCreatedHandler(db, Clock, NullLogger<Inventory.OrderCreatedHandler>.Instance).HandleAsync(e, TestDb.Ctx(), default);

        var ps5 = (await db.Products.FindAsync("PS5"))!;
        Assert.Equal(8, ps5.Available);
        Assert.Equal(2, ps5.Reserved);
        var reserved = Assert.Single(db.OutboxOf<StockReserved>());
        Assert.Equal(e.OrderId, reserved.OrderId);
        Assert.Equal((await db.Reservations.SingleAsync()).Id, reserved.ReservationId);
    }

    [Fact]
    public async Task OrderCreated_without_stock_emits_StockOutOfStock_and_keeps_stock_untouched()
    {
        var db = await InventoryAsync();

        await new Inventory.OrderCreatedHandler(db, Clock, NullLogger<Inventory.OrderCreatedHandler>.Instance)
            .HandleAsync(NewOrderCreated("SWITCH-2", 1), TestDb.Ctx(), default);

        Assert.Equal(0, (await db.Products.FindAsync("SWITCH-2"))!.Available);
        Assert.Empty(await db.Reservations.ToListAsync());
        var oos = Assert.Single(db.OutboxOf<StockOutOfStock>());
        Assert.Equal(0, oos.Available);
    }

    [Fact]
    public async Task PaymentFailed_compensates_by_releasing_the_reservation()
    {
        var db = await InventoryAsync();
        var e = NewOrderCreated(qty: 3);
        await new Inventory.OrderCreatedHandler(db, Clock, NullLogger<Inventory.OrderCreatedHandler>.Instance).HandleAsync(e, TestDb.Ctx(), default);

        var compensate = new Inventory.PaymentFailedHandler(db, Clock, NullLogger<Inventory.PaymentFailedHandler>.Instance);
        await compensate.HandleAsync(new PaymentFailed(e.OrderId, "recusado"), TestDb.Ctx(), default);
        await compensate.HandleAsync(new PaymentFailed(e.OrderId, "recusado"), TestDb.Ctx(), default); // outro MessageId: idempotente pelo estado

        var ps5 = (await db.Products.FindAsync("PS5"))!;
        Assert.Equal(10, ps5.Available);
        Assert.Equal(0, ps5.Reserved);
        Assert.Equal(InventoryDomain.ReservationStatus.Released, (await db.Reservations.SingleAsync()).Status);
        Assert.Single(db.OutboxOf<StockReleased>());
    }

    // ───────────────────────────── PaymentService ─────────────────────────────

    [Fact]
    public async Task StockReserved_charges_using_local_projection_and_emits_outcome_via_outbox()
    {
        var db = TestDb.New<PaymentPersistence.PaymentDbContext>();
        var created = NewOrderCreated() with { CardToken = "tok_declined" };
        await new Payment.OrderCreatedHandler(db).HandleAsync(created, TestDb.Ctx(), default);

        var handler = new Payment.StockReservedHandler(db, CardGateway, Clock, NullLogger<Payment.StockReservedHandler>.Instance);
        await handler.HandleAsync(new StockReserved(created.OrderId, Guid.NewGuid(), "PS5", 2), TestDb.Ctx(), default);

        Assert.Equal(PaymentDomain.PaymentStatus.Declined, (await db.Payments.SingleAsync()).Status);
        Assert.Single(db.OutboxOf<PaymentFailed>());
        Assert.Empty(db.OutboxOf<PaymentApproved>());
    }

    [Fact]
    public async Task StockReserved_before_projection_fails_so_broker_retries_later()
    {
        var db = TestDb.New<PaymentPersistence.PaymentDbContext>();
        var handler = new Payment.StockReservedHandler(db, CardGateway, Clock, NullLogger<Payment.StockReservedHandler>.Instance);

        await Assert.ThrowsAsync<ProjectionNotReadyException>(() =>
            handler.HandleAsync(new StockReserved(Guid.NewGuid(), Guid.NewGuid(), "PS5", 1), TestDb.Ctx(), default));
        Assert.Empty(await db.Payments.ToListAsync());
    }

    // ───────────────────────────── InvoiceService ─────────────────────────────

    [Fact]
    public async Task Prefeitura_down_throws_for_broker_retry_and_never_emits_compensation()
    {
        var dbName = Guid.NewGuid().ToString();
        var chaos = new ChaosSwitch("prefeitura");
        chaos.Configure(failNext: 2, outage: false);
        var gateway = new InvoiceInfra.SimulatedMunicipalInvoiceGateway(chaos, Clock);
        var evt = new PaymentApproved(Guid.NewGuid(), Guid.NewGuid(), "cli-1", "PS5", 1, 4499.90m);
        var messageId = Guid.NewGuid();

        // Tentativas 0 e 1 falham (cada entrega usa um DbContext novo, como no consumidor real)
        for (var retry = 0; retry < 2; retry++)
        {
            var attemptDb = TestDb.New<InvoicePersistence.InvoiceDbContext>(dbName);
            var h = new Invoice.PaymentApprovedHandler(attemptDb, gateway, Clock, NullLogger<Invoice.PaymentApprovedHandler>.Instance);
            await Assert.ThrowsAsync<InvoiceDomain.MunicipalInvoiceUnavailableException>(() =>
                h.HandleAsync(evt, TestDb.Ctx(nameof(PaymentApproved), messageId, retry), default));
        }

        // Nada foi gravado (nem o Inbox), então a reentrega será processada
        var check = TestDb.New<InvoicePersistence.InvoiceDbContext>(dbName);
        Assert.Empty(await check.InboxMessages.ToListAsync());
        Assert.Empty(await check.OutboxMessages.ToListAsync());

        // 3ª entrega: prefeitura voltou
        var db = TestDb.New<InvoicePersistence.InvoiceDbContext>(dbName);
        await new Invoice.PaymentApprovedHandler(db, gateway, Clock, NullLogger<Invoice.PaymentApprovedHandler>.Instance)
            .HandleAsync(evt, TestDb.Ctx(nameof(PaymentApproved), messageId, 2), default);

        var invoice = await db.Invoices.SingleAsync();
        Assert.Equal(2, invoice.FailedAttemptsBeforeSuccess);
        Assert.Single(db.OutboxOf<InvoiceIssued>());
        // Somente InvoiceIssued foi emitido: nenhum evento que reverta o pagamento.
        Assert.All(await db.OutboxMessages.ToListAsync(), m => Assert.Equal(nameof(InvoiceIssued), m.Type));
    }

    // ───────────────────────────── Outbox worker ─────────────────────────────

    [Fact]
    public async Task Outbox_processor_publishes_pending_messages_and_marks_them_processed()
    {
        var (db, order) = await PlacedOrderAsync();
        var publisher = new FakePublisher();
        var processor = new OutboxProcessor<OrderPersistence.OrderDbContext>(db, publisher, Clock, NullLogger<OutboxProcessor<OrderPersistence.OrderDbContext>>.Instance);

        Assert.Equal(1, await processor.ProcessBatchAsync(50, default));

        var sent = Assert.Single(publisher.Published);
        Assert.Equal(Exchanges.Events, sent.Exchange);
        Assert.Equal(nameof(OrderCreated), sent.RoutingKey);
        Assert.Equal(order.Id, sent.CorrelationId);
        var row = await db.OutboxMessages.SingleAsync();
        Assert.Equal(row.Id, sent.MessageId); // MessageId estável => consumidores deduplicam
        Assert.NotNull(row.ProcessedAt);

        Assert.Equal(0, await processor.ProcessBatchAsync(50, default)); // nada é publicado duas vezes
    }

    [Fact]
    public async Task Outbox_keeps_message_pending_when_broker_is_down_and_delivers_later()
    {
        var (db, _) = await PlacedOrderAsync();
        var publisher = new FakePublisher { Fail = true };
        var processor = new OutboxProcessor<OrderPersistence.OrderDbContext>(db, publisher, Clock, NullLogger<OutboxProcessor<OrderPersistence.OrderDbContext>>.Instance);

        Assert.Equal(0, await processor.ProcessBatchAsync(50, default));
        var row = await db.OutboxMessages.SingleAsync();
        Assert.Null(row.ProcessedAt);
        Assert.Equal(1, row.Attempts);
        Assert.Contains("broker", row.LastError);

        publisher.Fail = false; // broker voltou
        Assert.Equal(1, await processor.ProcessBatchAsync(50, default));
        Assert.NotNull((await db.OutboxMessages.SingleAsync()).ProcessedAt);
    }
}
