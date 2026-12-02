namespace Orchestration.Orchestrator.Saga;

/// <summary>
/// Classificação das transações de uma saga (Garcia-Molina &amp; Salem / Chris Richardson):
/// <list type="bullet">
///   <item><b>Compensable</b>: pode ser desfeita por uma transação de compensação. Ocorre ANTES do pivô.</item>
///   <item><b>Pivot</b>: ponto de não retorno (go/no-go). Se ela confirma, a saga obrigatoriamente vai até o fim.</item>
///   <item><b>Retryable</b>: ocorre DEPOIS do pivô; nunca falha "de verdade" — é re-tentada até concluir.</item>
///   <item><b>Compensation</b>: transação que desfaz um passo <b>Compensable</b> (fluxo reverso).</item>
/// </list>
/// </summary>
public enum StepKind { Compensable, Pivot, Retryable, Compensation }
