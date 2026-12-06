namespace LiveDeskEngine.Views;

// Commands and shutdown are requested on the UI dispatcher.
internal sealed class ExclusiveOperation(Action? onClosed = null) : IDisposable
{
    private CancellationTokenSource? active;
    private TaskCompletionSource? idle;
    public Task WhenIdle => idle?.Task ?? Task.CompletedTask;
    public bool Closed { get; private set; }

    public async Task Run(Func<CancellationToken, Task> command)
    {
        if (Closed || active is not null) return;
        using var request = new CancellationTokenSource();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        idle = finished;
        active = request;
        try { await command(request.Token); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            active = null;
            try { if (Closed) onClosed?.Invoke(); }
            finally { finished.SetResult(); idle = null; }
        }
    }

    public void Dispose()
    {
        if (Closed) return;
        Closed = true;
        if (active is null) onClosed?.Invoke();
        else active.Cancel();
    }
}
