using Orchestration.Contracts;

namespace Orchestration.Orchestrator.Saga;

public sealed class SagaPolicy
{
    /// <summary>Máximo de tentativas de um passo retentável antes de pedir intervenção manual.</summary>
    public int MaxAttempts { get; set; } = 6;

    /// <summary>Backoff exponencial: BaseDelay * 2^(tentativa-1), limitado a MaxDelay.</summary>
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Sem resposta após esse tempo, o comando pendente é reenviado (os serviços são idempotentes).</summary>
    public TimeSpan ReplyTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan BackoffFor(int attempt)
    {
        var factor = Math.Pow(2, Math.Max(0, attempt - 1));
        var delay = TimeSpan.FromMilliseconds(BaseDelay.TotalMilliseconds * factor);
        return delay > MaxDelay ? MaxDelay : delay;
    }
}

/// <summary>
/// Máquina de estados PURA do CheckoutOrchestrator: recebe o estado atual + um estímulo
/// (resposta de serviço, retry vencido, timeout) e devolve os comandos a enviar.
/// Não faz I/O — quem persiste o estado e grava os comandos no Outbox (na mesma transação) é o chamador.
/// </summary>
public sealed class CheckoutSagaStateMachine(SagaPolicy policy, TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public IReadOnlyList<ISagaMessage> Start(CheckoutSaga saga)
    {
        saga.Status = SagaStatus.Running;
        saga.CreatedAt = Now;
        AddLog(saga, "Saga iniciada");
        return Enter(saga, SagaStep.CreateOrder);
    }

    public IReadOnlyList<ISagaMessage> Handle(CheckoutSaga saga, ISagaMessage reply)
    {
        if (saga.IsTerminal || saga.AwaitingReplySince is null)
            return Ignore(saga, reply, "saga não aguarda resposta");

        switch (saga.CurrentStep, reply)
        {
            // ─── Compensáveis ───
            case (SagaStep.CreateOrder, OrderCreated):
                return CompleteAndAdvance(saga, $"Pedido {saga.OrderId} criado");

            case (SagaStep.ReserveStock, StockReserved r):
                saga.ReservationId = r.ReservationId;
                return CompleteAndAdvance(saga, $"Estoque reservado ({saga.Quantity}x {saga.Sku})");

            case (SagaStep.ReserveStock, StockOutOfStock r):
                return FailAndCompensate(saga, $"Sem estoque de {r.Sku}: solicitado {r.Requested}, disponível {r.Available}");

            // ─── Pivô ───
            case (SagaStep.ProcessPayment, PaymentApproved r):
                saga.PaymentId = r.PaymentId;
                saga.PivotPassed = true;
                AddLog(saga, "PIVÔ ultrapassado: pagamento aprovado. A partir daqui a saga só anda para frente (sem compensações).");
                return CompleteAndAdvance(saga, $"Pagamento {r.PaymentId} aprovado");

            case (SagaStep.ProcessPayment, PaymentFailed r):
                return FailAndCompensate(saga, $"Pagamento recusado: {r.Reason}");

            // ─── Retentáveis ───
            case (SagaStep.IssueInvoice, InvoiceIssued r):
                saga.InvoiceNumber = r.InvoiceNumber;
                return CompleteAndAdvance(saga, $"Nota fiscal {r.InvoiceNumber} emitida (tentativa {saga.StepAttempts})");

            case (SagaStep.IssueInvoice, InvoiceFailed r):
                return ScheduleRetry(saga, r.Reason);

            case (SagaStep.NotifyCustomer, NotificationSent):
                return Finish(saga);

            case (SagaStep.NotifyCustomer, NotificationFailed r):
                return ScheduleRetry(saga, r.Reason);

            // ─── Compensações ───
            case (SagaStep.CompensateReleaseStock, StockReleased):
                AddLog(saga, "Compensação concluída: estoque reposto");
                return NextCompensation(saga);

            case (SagaStep.CompensateCancelOrder, OrderCancelled):
                AddLog(saga, "Compensação concluída: pedido cancelado");
                return NextCompensation(saga);

            default:
                return Ignore(saga, reply, $"resposta inesperada para o passo {saga.CurrentStep}");
        }
    }

    /// <summary>Chamado pelo scheduler quando o horário do próximo retry chegou.</summary>
    public IReadOnlyList<ISagaMessage> OnRetryDue(CheckoutSaga saga)
    {
        if (saga.IsTerminal || saga.NextRetryAt is null || saga.NextRetryAt > Now) return [];

        saga.StepAttempts++;
        saga.NextRetryAt = null;
        saga.AwaitingReplySince = Now;
        AddLog(saga, $"Retry: tentativa {saga.StepAttempts}/{policy.MaxAttempts} de {saga.CurrentStep}");
        return [BuildCommand(saga)];
    }

    /// <summary>
    /// Recuperação: se nenhuma resposta chegou dentro do timeout (serviço caiu, mensagem perdida etc.),
    /// reenvia o MESMO comando. Os serviços são idempotentes por OrderId, então reenvio é seguro.
    /// </summary>
    public IReadOnlyList<ISagaMessage> OnTimeout(CheckoutSaga saga)
    {
        if (saga.IsTerminal || saga.AwaitingReplySince is null || Now - saga.AwaitingReplySince < policy.ReplyTimeout) return [];

        saga.TimeoutResends++;
        saga.AwaitingReplySince = Now;
        AddLog(saga, $"Sem resposta em {policy.ReplyTimeout.TotalSeconds:0}s para {saga.CurrentStep}; reenviando comando (reenvio #{saga.TimeoutResends})");
        return [BuildCommand(saga)];
    }

    /// <summary>Operador decide retomar uma saga parada em intervenção manual (ex.: prefeitura voltou).</summary>
    public IReadOnlyList<ISagaMessage> ResumeManually(CheckoutSaga saga)
    {
        if (saga.Status != SagaStatus.RequiresManualIntervention)
            throw new InvalidOperationException($"Saga {saga.Id} não está aguardando intervenção manual");

        saga.Status = saga.PivotPassed || saga.FailureReason is null ? SagaStatus.Running : SagaStatus.Compensating;
        AddLog(saga, "Retomada manual pelo operador");
        return Enter(saga, saga.CurrentStep);
    }

    // ───────────────────────────── transições internas ─────────────────────────────

    private IReadOnlyList<ISagaMessage> CompleteAndAdvance(CheckoutSaga saga, string message)
    {
        var definition = CheckoutSagaDefinition.Get(saga.CurrentStep);
        if (definition.Kind == StepKind.Compensable)
            saga.CompletedCompensableSteps.Add(saga.CurrentStep);

        AddLog(saga, $"[{definition.Kind}] {message}");
        var next = CheckoutSagaDefinition.Next(saga.CurrentStep)!.Value;
        return Enter(saga, next);
    }

    private IReadOnlyList<ISagaMessage> FailAndCompensate(CheckoutSaga saga, string reason)
    {
        // Garantia estrutural: depois do pivô NÃO existe compensação. Nunca estornamos um pagamento aprovado.
        if (saga.PivotPassed)
            throw new InvalidOperationException($"Saga {saga.Id}: tentativa de compensar após o pivô — proibido.");

        saga.Status = SagaStatus.Compensating;
        saga.FailureReason = reason;
        AddLog(saga, $"FALHA: {reason}. Iniciando compensações em ordem reversa: [{string.Join(" -> ", Enumerable.Reverse(saga.CompletedCompensableSteps))}]");
        return NextCompensation(saga);
    }

    private IReadOnlyList<ISagaMessage> NextCompensation(CheckoutSaga saga)
    {
        if (saga.CompletedCompensableSteps.Count == 0)
        {
            AddLog(saga, "Todas as compensações executadas; notificando cliente sobre o cancelamento");
            return Enter(saga, SagaStep.NotifyCustomer);
        }

        var last = saga.CompletedCompensableSteps[^1];
        saga.CompletedCompensableSteps.RemoveAt(saga.CompletedCompensableSteps.Count - 1);
        var compensation = CheckoutSagaDefinition.Get(last).Compensation!.Value;
        return Enter(saga, compensation);
    }

    private IReadOnlyList<ISagaMessage> ScheduleRetry(CheckoutSaga saga, string reason)
    {
        var definition = CheckoutSagaDefinition.Get(saga.CurrentStep);
        if (definition.Kind != StepKind.Retryable)
            throw new InvalidOperationException($"{saga.CurrentStep} não é retentável");

        saga.AwaitingReplySince = null;

        if (saga.StepAttempts >= policy.MaxAttempts)
        {
            saga.Status = SagaStatus.RequiresManualIntervention;
            saga.NextRetryAt = null;
            AddLog(saga, $"Tentativas esgotadas ({saga.StepAttempts}) em {saga.CurrentStep}: {reason}. " +
                         (saga.PivotPassed
                             ? "Pagamento PERMANECE APROVADO (sem estorno automático). Intervenção manual necessária."
                             : "Intervenção manual necessária."));
            return [];
        }

        var delay = policy.BackoffFor(saga.StepAttempts);
        saga.NextRetryAt = Now + delay;
        AddLog(saga, $"[Retryable] {saga.CurrentStep} falhou (tentativa {saga.StepAttempts}/{policy.MaxAttempts}): {reason}. " +
                     $"Próxima tentativa em {delay.TotalSeconds:0.#}s. Nenhuma compensação será disparada.");
        return [];
    }

    private IReadOnlyList<ISagaMessage> Finish(CheckoutSaga saga)
    {
        saga.Status = saga.Status == SagaStatus.Compensating ? SagaStatus.Compensated : SagaStatus.Completed;
        saga.CurrentStep = SagaStep.Finished;
        saga.AwaitingReplySince = null;
        saga.NextRetryAt = null;
        AddLog(saga, saga.Status == SagaStatus.Completed
            ? "Saga CONCLUÍDA com sucesso"
            : $"Saga COMPENSADA (pedido cancelado): {saga.FailureReason}");
        return [];
    }

    private IReadOnlyList<ISagaMessage> Enter(CheckoutSaga saga, SagaStep step)
    {
        saga.CurrentStep = step;
        saga.StepAttempts = 1;
        saga.TimeoutResends = 0;
        saga.NextRetryAt = null;
        saga.AwaitingReplySince = Now;
        var command = BuildCommand(saga);
        AddLog(saga, $"Enviando comando {command.GetType().Name}");
        return [command];
    }

    private static ISagaMessage BuildCommand(CheckoutSaga s) => s.CurrentStep switch
    {
        SagaStep.CreateOrder => new CreateOrder(s.Id, s.OrderId, s.CustomerId, s.Sku, s.Quantity, s.Amount),
        SagaStep.ReserveStock => new ReserveStock(s.Id, s.OrderId, s.Sku, s.Quantity),
        SagaStep.ProcessPayment => new ProcessPayment(s.Id, s.OrderId, s.CustomerId, s.Amount, s.CardToken),
        SagaStep.IssueInvoice => new IssueInvoice(s.Id, s.OrderId, s.CustomerId, s.Sku, s.Quantity, s.Amount, s.StepAttempts),
        SagaStep.NotifyCustomer when s.Status == SagaStatus.Compensating || (!s.PivotPassed && s.FailureReason is not null) =>
            new SendNotification(s.Id, s.OrderId, s.CustomerId, s.Email, NotificationKind.OrderCancelled,
                $"Seu pedido {s.OrderId} foi cancelado: {s.FailureReason}", s.StepAttempts),
        SagaStep.NotifyCustomer =>
            new SendNotification(s.Id, s.OrderId, s.CustomerId, s.Email, NotificationKind.OrderConfirmed,
                $"Pedido {s.OrderId} confirmado! NF {s.InvoiceNumber}", s.StepAttempts),
        SagaStep.CompensateReleaseStock => new ReleaseStock(s.Id, s.OrderId),
        SagaStep.CompensateCancelOrder => new CancelOrder(s.Id, s.OrderId, s.FailureReason ?? "compensação"),
        _ => throw new InvalidOperationException($"Passo {s.CurrentStep} não possui comando"),
    };

    private IReadOnlyList<ISagaMessage> Ignore(CheckoutSaga saga, ISagaMessage reply, string why)
    {
        AddLog(saga, $"Resposta {reply.GetType().Name} ignorada ({why}) — duplicata/atrasada");
        return [];
    }

    private void AddLog(CheckoutSaga saga, string message)
    {
        saga.UpdatedAt = Now;
        saga.Log.Add(new SagaLogEntry { SagaId = saga.Id, At = Now, Step = saga.CurrentStep.ToString(), Message = message });
    }
}
