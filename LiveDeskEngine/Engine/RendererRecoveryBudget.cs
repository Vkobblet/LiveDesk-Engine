using System.Runtime.CompilerServices;

namespace LiveDeskEngine.Engine;

internal sealed class RendererRecoveryBudget
{
    public const int MaximumFailures = 3;
    private readonly ConditionalWeakTable<object, object> failed = new();
    private static readonly object Recorded = new();

    public int Failures { get; private set; }

    public bool RecordFailure(object renderer)
    {
        if (Failures < MaximumFailures && failed.TryAdd(renderer, Recorded)) Failures++;
        return Failures >= MaximumFailures;
    }

    public void Reset()
    {
        failed.Clear();
        Failures = 0;
    }
}
