namespace Orchestration.Orchestrator.Saga;

/// <summary>Política central de retry/timeout do orquestrador (seção "Saga" da configuração).</summary>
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
