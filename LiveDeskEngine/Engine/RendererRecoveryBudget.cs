namespace LiveDeskEngine.Engine;

// Count distinct failed renderer instances, even when a replacement started successfully.
internal sealed class RendererRecoveryBudget
{
    public const int MaximumFailures = 3;
    private readonly HashSet<object> failed = new(ReferenceEqualityComparer.Instance);

    public int Failures => failed.Count;
    public bool RecordFailure(object renderer)
    {
        if (failed.Count < MaximumFailures) failed.Add(renderer);
        return failed.Count >= MaximumFailures;
    }

    public void Reset() => failed.Clear();
}
