using Microsoft.Extensions.Time.Testing;
using Orchestration.Contracts;
using Orchestration.Orchestrator.Saga;

namespace Orchestration.Tests;

/// <summary>Testes da máquina de estados do CheckoutOrchestrator: transições, compensações e retries.</summary>
public sealed class CheckoutSagaStateMachineTests
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero));
    private readonly SagaPolicy _policy = new() { MaxAttempts = 4, BaseDelay = TimeSpan.FromSeconds(2), MaxDelay = TimeSpan.FromSeconds(30), ReplyTimeout = TimeSpan.FromSeconds(30) };
    private readonly CheckoutSagaStateMachine _machine;

    public CheckoutSagaStateMachineTests() => _machine = new CheckoutSagaStateMachine(_policy, _clock);

    private static CheckoutSaga NewSaga(string cardToken = "tok_visa") => new()
    {
        Id = Guid.NewGuid(), OrderId = Guid.NewGuid(), CustomerId = "cli-1", Email = "cli@x.com",
        Sku = "PS5", Quantity = 1, Amount = 4499.90m, CardToken = cardToken,
    };

    private static T Single<T>(IReadOnlyList<ISagaMessage> commands) => Assert.IsType<T>(Assert.Single(commands));

    private CheckoutSaga SagaAtPaymentStep()
    {
        var saga = NewSaga();
        _machine.Start(saga);
        _machine.Handle(saga, new OrderCreated(saga.Id, saga.OrderId));
        _machine.Handle(saga, new StockReserved(saga.Id, saga.OrderId, Guid.NewGuid()));
        Assert.Equal(SagaStep.ProcessPayment, saga.CurrentStep);
        return saga;
    }

    private CheckoutSaga SagaAtInvoiceStep()
    {
        var saga = SagaAtPaymentStep();
        _machine.Handle(saga, new PaymentApproved(saga.Id, saga.OrderId, Guid.NewGuid()));
        Assert.Equal(SagaStep.IssueInvoice, saga.CurrentStep);
        return saga;
    }

    [Fact]
    public void Definition_classifies_steps_explicitly()
    {
        Assert.Equal(StepKind.Compensable, CheckoutSagaDefinition.CreateOrder.Kind);
        Assert.Equal(SagaStep.CompensateCancelOrder, CheckoutSagaDefinition.CreateOrder.Compensation);
        Assert.Equal(StepKind.Compensable, CheckoutSagaDefinition.ReserveStock.Kind);
        Assert.Equal(SagaStep.CompensateReleaseStock, CheckoutSagaDefinition.ReserveStock.Compensation);
        Assert.Equal(StepKind.Pivot, CheckoutSagaDefinition.ProcessPayment.Kind);
        Assert.Equal(StepKind.Retryable, CheckoutSagaDefinition.IssueInvoice.Kind);
        Assert.Equal(StepKind.Retryable, CheckoutSagaDefinition.NotifyCustomer.Kind);

        // Nenhum passo pivô ou retentável possui compensação.
        Assert.All(CheckoutSagaDefinition.ForwardSteps.Where(s => s.Kind != StepKind.Compensable), s => Assert.Null(s.Compensation));
        // Todos os compensáveis vêm antes do pivô.
        var steps = CheckoutSagaDefinition.ForwardSteps.ToList();
        var pivotIndex = steps.FindIndex(s => s.Kind == StepKind.Pivot);
        Assert.All(steps.Take(pivotIndex), s => Assert.Equal(StepKind.Compensable, s.Kind));
        Assert.All(steps.Skip(pivotIndex + 1), s => Assert.Equal(StepKind.Retryable, s.Kind));
    }

    [Fact]
    public void Happy_path_walks_all_steps_and_completes()
    {
        var saga = NewSaga();

        var create = Single<CreateOrder>(_machine.Start(saga));
        Assert.Equal(saga.OrderId, create.OrderId);
        Assert.Equal(SagaStatus.Running, saga.Status);

        Single<ReserveStock>(_machine.Handle(saga, new OrderCreated(saga.Id, saga.OrderId)));
        var pay = Single<ProcessPayment>(_machine.Handle(saga, new StockReserved(saga.Id, saga.OrderId, Guid.NewGuid())));
        Assert.Equal(saga.Amount, pay.Amount);
        Assert.False(saga.PivotPassed);

        Single<IssueInvoice>(_machine.Handle(saga, new PaymentApproved(saga.Id, saga.OrderId, Guid.NewGuid())));
        Assert.True(saga.PivotPassed);

        var notify = Single<SendNotification>(_machine.Handle(saga, new InvoiceIssued(saga.Id, saga.OrderId, "NFSe-1")));
        Assert.Equal(NotificationKind.OrderConfirmed, notify.Kind);

        Assert.Empty(_machine.Handle(saga, new NotificationSent(saga.Id, saga.OrderId)));
        Assert.Equal(SagaStatus.Completed, saga.Status);
        Assert.Equal(SagaStep.Finished, saga.CurrentStep);
        Assert.Equal("NFSe-1", saga.InvoiceNumber);
        Assert.Equal([SagaStep.CreateOrder, SagaStep.ReserveStock], saga.CompletedCompensableSteps);
    }

    [Fact]
    public void Payment_failure_compensates_in_reverse_order_release_stock_then_cancel_order()
    {
        var saga = SagaAtPaymentStep();

        // 1ª compensação: o ÚLTIMO passo compensável concluído (ReserveStock)
        var release = Single<ReleaseStock>(_machine.Handle(saga, new PaymentFailed(saga.Id, saga.OrderId, "Cartão recusado")));
        Assert.Equal(saga.OrderId, release.OrderId);
        Assert.Equal(SagaStatus.Compensating, saga.Status);
        Assert.Equal(SagaStep.CompensateReleaseStock, saga.CurrentStep);
        Assert.Contains("Cartão recusado", saga.FailureReason);

        // 2ª compensação: o primeiro passo (CreateOrder)
        var cancel = Single<CancelOrder>(_machine.Handle(saga, new StockReleased(saga.Id, saga.OrderId)));
        Assert.Contains("Cartão recusado", cancel.Reason);
        Assert.Equal(SagaStep.CompensateCancelOrder, saga.CurrentStep);

        // Compensações concluídas => notifica cancelamento (retentável)
        var notify = Single<SendNotification>(_machine.Handle(saga, new OrderCancelled(saga.Id, saga.OrderId)));
        Assert.Equal(NotificationKind.OrderCancelled, notify.Kind);

        Assert.Empty(_machine.Handle(saga, new NotificationSent(saga.Id, saga.OrderId)));
        Assert.Equal(SagaStatus.Compensated, saga.Status);
        Assert.Empty(saga.CompletedCompensableSteps);
        Assert.False(saga.PivotPassed);
    }

    [Fact]
    public void Out_of_stock_compensates_only_the_order()
    {
        var saga = NewSaga();
        _machine.Start(saga);
        _machine.Handle(saga, new OrderCreated(saga.Id, saga.OrderId));

        var cancel = Single<CancelOrder>(_machine.Handle(saga, new StockOutOfStock(saga.Id, saga.OrderId, "PS5", 1, 0)));
        Assert.Contains("Sem estoque", cancel.Reason);
        Assert.Equal(SagaStatus.Compensating, saga.Status);

        Single<SendNotification>(_machine.Handle(saga, new OrderCancelled(saga.Id, saga.OrderId)));
        _machine.Handle(saga, new NotificationSent(saga.Id, saga.OrderId));
        Assert.Equal(SagaStatus.Compensated, saga.Status);
    }

    [Fact]
    public void Invoice_failure_after_pivot_schedules_retry_with_exponential_backoff_and_never_compensates()
    {
        var saga = SagaAtInvoiceStep();
        var start = _clock.GetUtcNow().UtcDateTime;

        // Falha 1 => retry em 2s
        Assert.Empty(_machine.Handle(saga, new InvoiceFailed(saga.Id, saga.OrderId, "Prefeitura 503")));
        Assert.Equal(SagaStatus.Running, saga.Status);
        Assert.Equal(start.AddSeconds(2), saga.NextRetryAt);

        // Antes do horário: nada acontece
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(_machine.OnRetryDue(saga));

        // Vence => reenvia IssueInvoice (tentativa 2)
        _clock.Advance(TimeSpan.FromSeconds(1));
        var retry = Single<IssueInvoice>(_machine.OnRetryDue(saga));
        Assert.Equal(2, retry.Attempt);

        // Falha 2 => retry em 4s (exponencial)
        var now = _clock.GetUtcNow().UtcDateTime;
        _machine.Handle(saga, new InvoiceFailed(saga.Id, saga.OrderId, "Prefeitura 503"));
        Assert.Equal(now.AddSeconds(4), saga.NextRetryAt);

        _clock.Advance(TimeSpan.FromSeconds(4));
        Single<IssueInvoice>(_machine.OnRetryDue(saga));

        // Prefeitura volta => segue para notificação
        Single<SendNotification>(_machine.Handle(saga, new InvoiceIssued(saga.Id, saga.OrderId, "NFSe-42")));
        _machine.Handle(saga, new NotificationSent(saga.Id, saga.OrderId));

        Assert.Equal(SagaStatus.Completed, saga.Status);
        Assert.True(saga.PivotPassed);
        Assert.NotNull(saga.PaymentId);
        Assert.DoesNotContain(saga.Log, l => l.Message.Contains("Iniciando compensações"));
    }

    [Fact]
    public void Invoice_retries_exhausted_requires_manual_intervention_and_keeps_payment()
    {
        var saga = SagaAtInvoiceStep();
        var paymentId = saga.PaymentId;
        var emitted = new List<ISagaMessage>();

        for (var attempt = 1; attempt <= _policy.MaxAttempts; attempt++)
        {
            emitted.AddRange(_machine.Handle(saga, new InvoiceFailed(saga.Id, saga.OrderId, "Prefeitura fora do ar")));
            if (saga.Status == SagaStatus.RequiresManualIntervention) break;
            _clock.Advance(_policy.MaxDelay);
            emitted.AddRange(_machine.OnRetryDue(saga));
        }

        Assert.Equal(SagaStatus.RequiresManualIntervention, saga.Status);
        Assert.Equal(_policy.MaxAttempts, saga.StepAttempts);
        Assert.Equal(paymentId, saga.PaymentId);
        // Nenhum comando de compensação foi emitido em momento algum.
        Assert.All(emitted, c => Assert.IsType<IssueInvoice>(c));
        Assert.Contains(saga.Log, l => l.Message.Contains("PERMANECE APROVADO"));

        // Operador retoma depois que a prefeitura volta
        var resumed = Single<IssueInvoice>(_machine.ResumeManually(saga));
        Assert.Equal(1, resumed.Attempt);
        Assert.Equal(SagaStatus.Running, saga.Status);
    }

    [Fact]
    public void Compensation_after_pivot_is_structurally_forbidden()
    {
        var saga = SagaAtInvoiceStep();
        // Força um cenário inválido: uma resposta de falha de pagamento atrasada chega depois do pivô.
        saga.CurrentStep = SagaStep.ProcessPayment;
        Assert.Throws<InvalidOperationException>(() => _machine.Handle(saga, new PaymentFailed(saga.Id, saga.OrderId, "atrasada")));
    }

    [Fact]
    public void Duplicate_or_stale_replies_are_ignored()
    {
        var saga = NewSaga();
        _machine.Start(saga);
        _machine.Handle(saga, new OrderCreated(saga.Id, saga.OrderId));

        // OrderCreated duplicado (reenvio) quando já estamos em ReserveStock
        Assert.Empty(_machine.Handle(saga, new OrderCreated(saga.Id, saga.OrderId)));
        Assert.Equal(SagaStep.ReserveStock, saga.CurrentStep);

        // Falha de NF duplicada não conta duas tentativas
        var invoiceSaga = SagaAtInvoiceStep();
        _machine.Handle(invoiceSaga, new InvoiceFailed(invoiceSaga.Id, invoiceSaga.OrderId, "503"));
        var nextRetry = invoiceSaga.NextRetryAt;
        Assert.Empty(_machine.Handle(invoiceSaga, new InvoiceFailed(invoiceSaga.Id, invoiceSaga.OrderId, "503")));
        Assert.Equal(1, invoiceSaga.StepAttempts);
        Assert.Equal(nextRetry, invoiceSaga.NextRetryAt);
    }

    [Fact]
    public void Missing_reply_triggers_resend_of_the_same_command_after_timeout()
    {
        var saga = SagaAtPaymentStep();

        _clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Empty(_machine.OnTimeout(saga));

        _clock.Advance(TimeSpan.FromSeconds(25));
        var resent = Single<ProcessPayment>(_machine.OnTimeout(saga));
        Assert.Equal(saga.OrderId, resent.OrderId); // mesma chave de idempotência
        Assert.Equal(1, saga.TimeoutResends);
        Assert.Equal(SagaStep.ProcessPayment, saga.CurrentStep);
    }

    [Fact]
    public void Terminal_saga_ignores_everything()
    {
        var saga = SagaAtPaymentStep();
        _machine.Handle(saga, new PaymentFailed(saga.Id, saga.OrderId, "x"));
        _machine.Handle(saga, new StockReleased(saga.Id, saga.OrderId));
        _machine.Handle(saga, new OrderCancelled(saga.Id, saga.OrderId));
        _machine.Handle(saga, new NotificationSent(saga.Id, saga.OrderId));
        Assert.Equal(SagaStatus.Compensated, saga.Status);

        Assert.Empty(_machine.Handle(saga, new PaymentApproved(saga.Id, saga.OrderId, Guid.NewGuid())));
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Empty(_machine.OnTimeout(saga));
        Assert.Equal(SagaStatus.Compensated, saga.Status);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 4)]
    [InlineData(3, 8)]
    [InlineData(4, 16)]
    [InlineData(5, 30)] // limitado a MaxDelay
    [InlineData(10, 30)]
    public void Backoff_is_exponential_and_capped(int attempt, int expectedSeconds) =>
        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), _policy.BackoffFor(attempt));
}
