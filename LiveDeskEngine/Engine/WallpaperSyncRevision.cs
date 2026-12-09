namespace LiveDeskEngine.Engine;

// The WPF dispatcher owns requests. A revision can abandon its wait without
// cancelling the underlying operation, which may be shared or owned by WebView2.
internal sealed class WallpaperSyncRevision
{
    private Attempt? active;

    internal ulong Current { get; private set; }

    internal Attempt Capture() => active ??= new Attempt();

    internal void Supersede()
    {
        Current++;
        var previous = active;
        active = null;
        previous?.Supersede();
    }

    internal bool IsCurrent(ulong revision) => revision == Current;

    internal static void ObserveFault(Task task) =>
        _ = task.ContinueWith(static failed => { _ = failed.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    internal sealed class Attempt
    {
        private readonly TaskCompletionSource superseded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Supersede() => superseded.TrySetResult();

        internal async Task WaitAsync(Task operation, TimeSpan timeout)
        {
            Task winner = await Task.WhenAny(operation, superseded.Task).WaitAsync(timeout);
            if (ReferenceEquals(winner, superseded.Task) || superseded.Task.IsCompleted)
                throw new OperationCanceledException("Обои уже заменены новым запросом.");
            await operation;
        }
    }
}
