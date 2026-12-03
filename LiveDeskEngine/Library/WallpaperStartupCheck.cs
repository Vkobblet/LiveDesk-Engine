namespace LiveDeskEngine.Library;

internal static class WallpaperStartupCheck
{
    internal static async Task Wait(Func<bool> ready, Func<string?> error, TimeSpan timeout, CancellationToken token)
    {
        long started = Environment.TickCount64;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            if (ready()) return;
            if (error() is { } failure) throw new InvalidOperationException(failure);
            long remaining = (long)timeout.TotalMilliseconds - (Environment.TickCount64 - started);
            if (remaining <= 0) throw new TimeoutException("Движок не подтвердил готовность окна обоев.");
            await Task.Delay((int)Math.Min(150, remaining), token);
        }
    }
}
