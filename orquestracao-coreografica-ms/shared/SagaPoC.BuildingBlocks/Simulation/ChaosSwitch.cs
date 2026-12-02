namespace SagaPoC.BuildingBlocks.Simulation;

/// <summary>
/// "Chaos switch" em memória para simular indisponibilidade de dependências externas
/// (webservice da prefeitura para NF-e, provedor de e-mail etc.).
/// </summary>
public sealed class ChaosSwitch(string dependencyName)
{
    private int _failNext;
    private volatile bool _outage;

    public string DependencyName { get; } = dependencyName;
    public int FailNext => Volatile.Read(ref _failNext);
    public bool Outage => _outage;

    public void Configure(int failNext, bool outage)
    {
        Interlocked.Exchange(ref _failNext, Math.Max(0, failNext));
        _outage = outage;
    }

    public void Reset() => Configure(failNext: 0, outage: false);

    /// <summary>Retorna true se esta chamada deve falhar (consome uma "falha agendada").</summary>
    public bool ShouldFail()
    {
        if (_outage) return true;
        while (true)
        {
            var current = Volatile.Read(ref _failNext);
            if (current <= 0) return false;
            if (Interlocked.CompareExchange(ref _failNext, current - 1, current) == current) return true;
        }
    }
}
