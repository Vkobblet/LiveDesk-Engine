using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using Brushes = System.Windows.Media.Brushes;
using System.Windows.Interop;
using System.Windows.Threading;
using LiveDeskEngine.Library;
using Microsoft.Web.WebView2.Core;
using Forms = System.Windows.Forms;

namespace LiveDeskEngine.Engine;

internal sealed class WallpaperEngine : IDisposable
{
    private sealed record Output(HwndSource Window, DesktopShell.Host Host, Surface Surface, string Id, Rectangle Bounds,
        bool Interactive, bool Diagnostic)
    {
        public nint Handle => Window.IsDisposed ? 0 : Window.Handle;
        public bool AttachmentVerified { get; set; }
        public void Close()
        {
            Surface.Dispose();
            Window.Dispose();
        }
    }

    private readonly Store store;
    private readonly SceneLog sceneLog;
    private readonly DispatcherTimer timer;
    private readonly WinEventCallback foregroundCallback;
    private readonly nint[] foregroundHooks;
    private readonly AudioMeter audio = new();
    private readonly Dictionary<string, Output> outputs = new();
    private readonly uint explorerRestart = RegisterWindowMessage("TaskbarCreated");
    private readonly Guid displayPower = new("6fe69556-704a-47a0-8f24-c28d936fda47");
    private Task<CoreWebView2Environment>? environment;
    private HwndSource? notifications;
    private nint powerCookie;
    private string hostDetails = "Окна Explorer ещё не проверены.";
    private readonly WallpaperSyncRevision syncRevision = new();
    private bool ticking;
    private bool disposed;
    private bool dirty = true;
    private int synchronizationFailures;
    private readonly RendererRecoveryBudget rendererRecovery = new();
    private bool retryBlocked;
    private const int MaximumSynchronizationAttempts = 3;
    private static readonly Assembly BuildAssembly = typeof(WallpaperEngine).Assembly;
    private static readonly string BuildVersion = BuildAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? BuildAssembly.GetName().Version?.ToString()
        ?? "не указана";
    private bool locked;
    private bool displayOff;
    private bool sleeping;
    private bool memoryPaused;
    private bool manualPaused;
    private long nextSystemCheck;
    private long nextAttempt;
    private long nextScheduleCheck;
    private readonly Dictionary<string, string> activeSchedules = new();
    private int audioPreviews;
    private string? lastError;
    private uint explorerPid;
    private bool foregroundChanged = true;
    private long nextForegroundCheck;
    private uint foregroundEventTime;
    private bool restartDesktop;
    private string stage = "Ожидание назначения.";
    private bool acceptanceTest;
    private (string Target, Wallpaper Item)? testAssignment;
    private readonly Settings testSettings = new() { AudioReactive = false };
    private HashSet<string> covered = [];
    private bool rulePaused;
    private bool batteryPaused;
    private nint messageWindow;

    public bool ManuallyPaused => manualPaused;
    public bool MemoryPaused => memoryPaused;
    public double AudioLevel => audio.Level;

    public void SetAudioPreview(bool enabled)
    {
        audioPreviews = Math.Max(0, audioPreviews + (enabled ? 1 : -1));
        if (enabled && store.Settings.AudioReactive) audio.Start();
    }
    public string? LastError => lastError;
    public string? ApplyStatus => WallpaperPlayback.RequestStatus(memoryPaused,
        lastError ?? (store.Settings.Assignments.Count > 0 ? stage : null));
    public event Action? StateChanged;
    public event Action? NextRequested;
    public event Action? ActivateRequested;
    public event Action? TestRequested;

    public WallpaperEngine(Store store, nint messageWindow)
    {
        this.store = store;
        sceneLog = new SceneLog(store.Root);
        this.messageWindow = messageWindow;
        notifications = HwndSource.FromHwnd(messageWindow);
        notifications?.AddHook(Message);
        powerCookie = RegisterPowerSettingNotification(messageWindow, in displayPower, 0);
        WTSRegisterSessionNotification(messageWindow, 0);
        RegisterHotKey(messageWindow, 1, 0x4003, 0x50);
        RegisterHotKey(messageWindow, 2, 0x4003, 0x4E);
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(40) };
        timer.Tick += Tick;
        explorerPid = Desktop.ExplorerProcess();
        foregroundCallback = ForegroundEvent;
        foregroundHooks =
        [
            SetWinEventHook(0x0003, 0x0003, 0, foregroundCallback, 0, 0, 0), // foreground (including shell)
            SetWinEventHook(0x0016, 0x0017, 0, foregroundCallback, 0, 0, 0), // minimize start/end
            SetWinEventHook(0x0020, 0x0020, 0, foregroundCallback, 0, 0, 0)  // desktop switch when exposed by WinEvent
        ];
        timer.Start();
    }

    public Task<CoreWebView2Environment> EnvironmentTask()
    {
        if (environment is null || environment.IsFaulted)
        {
            environment = Surface.CreateEnvironment(store.Root);
            WallpaperSyncRevision.ObserveFault(environment);
        }
        return environment;
    }

    public string SceneLogPath => sceneLog.Path;
    public void AppendSceneLog(System.Text.StringBuilder report) => sceneLog.AppendSnapshot(report);

    public void SetPaused(bool value)
    {
        manualPaused = value;
        var request = WallpaperPlayback.PauseRequest(value, memoryPaused, retryBlocked);
        memoryPaused = request.MemoryPaused;
        retryBlocked = request.RetryBlocked;
        if (request.Reconcile)
        {
            // Explicit Resume after a memory-cap shutdown permits one fresh
            // attempt even when one display exhausted the previous budget.
            lastError = null;
            synchronizationFailures = 0;
            rendererRecovery.Reset();
            dirty = false;
            stage = "Возобновление. Проверяю последнее сохранённое назначение.";
            Invalidate();
        }
        StateChanged?.Invoke();
    }

    public bool Apply(string target, Wallpaper item, bool manual = true)
    {
        if (!item.CanApply) throw new InvalidOperationException(item.CompatibilityNotice);
        var connectedDisplays = manual && target != Store.Span
            ? Forms.Screen.AllScreens.Select(screen => screen.DeviceName)
            : null;
        if (!DesktopAssignments.TrySet(store.Settings.Assignments, target, item.Id, connectedDisplays))
        {
            sceneLog.Write($"Назначение не изменено: экран {target} недоступен.");
            return false;
        }
        store.Save();
        if (manual) syncRevision.Supersede();
        if (manual || !retryBlocked) stage = "Назначение сохранено. Проверяю создание окна и загрузку.";
        sceneLog.Write($"Назначены {item.Name} ({item.Kind}, ID {item.Id}), экран {target}.");
        if (manual)
        {
            lastError = null;
            synchronizationFailures = 0;
            rendererRecovery.Reset();
            retryBlocked = false;
            dirty = false;
        }
        Invalidate();
        StateChanged?.Invoke();
        return true;
    }

    public void Clear(string? target = null)
    {
        if (target is null) store.Settings.Assignments.Clear();
        else store.Settings.Assignments.Remove(target);
        store.Save();
        syncRevision.Supersede();
        synchronizationFailures = 0;
        rendererRecovery.Reset();
        retryBlocked = false;
        lastError = null;
        stage = "Назначение обоев снято.";
        dirty = false;
        Invalidate();
        StateChanged?.Invoke();
    }

    public void Invalidate()
    {
        if (retryBlocked) return;
        if (!dirty) nextAttempt = 0;
        dirty = true;
    }

    private nint Message(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (Desktop.ActivateMessage != 0 && (uint)message == Desktop.ActivateMessage)
        {
            ActivateRequested?.Invoke();
            handled = true;
            return 0;
        }
        if (Desktop.TestMessage != 0 && (uint)message == Desktop.TestMessage)
        {
            TestRequested?.Invoke();
            handled = true;
            return 0;
        }
        if ((uint)message == explorerRestart)
        {
            uint current = Desktop.ExplorerProcess();
            if (WallpaperPlayback.DesktopOwnerChanged(explorerPid, current))
            {
                sceneLog.Write($"Explorer: TaskbarCreated, PID {explorerPid} → {current}; восстановление окон.");
                restartDesktop = true;
                if (!retryBlocked) syncRevision.Supersede();
                Invalidate();
            }
            if (current != 0) explorerPid = current;
            RefreshForeground();
        }
        else if (message == 0x007E || message == 0x0219)
        {
            if (message == 0x007E && !retryBlocked) syncRevision.Supersede();
            Invalidate();
        }
        if (message == 0x02B1)
        {
            if (wParam == 7) { locked = true; RefreshForeground(); }
            if (wParam == 8) { locked = false; RefreshForeground(); }
        }
        if (message == 0x0218)
        {
            if (wParam == 4) { sleeping = true; RefreshForeground(); }
            if (wParam == 7 || wParam == 18)
            {
                sleeping = false;
                RefreshForeground();
            }
            if (wParam == 0x8013 && lParam != 0 &&
                Marshal.PtrToStructure<Guid>(lParam) == displayPower && Marshal.ReadInt32(lParam, 16) >= 4)
            {
                displayOff = Marshal.ReadInt32(lParam, 20) == 0;
                RefreshForeground();
            }
        }
        if (message == 0x0312)
        {
            if (wParam == 1) SetPaused(!manualPaused);
            if (wParam == 2) NextRequested?.Invoke();
            handled = true;
        }
        return 0;
    }

    private void ForegroundEvent(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time)
    {
        foregroundEventTime = time;
        RefreshForeground();
    }

    private void RefreshForeground()
    {
        if (disposed || foregroundChanged) return;
        foregroundChanged = true;
        // Queue one refresh after Explorer applies the window change; the timer is a fallback.
        timer.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Tick(null, EventArgs.Empty)));
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (ticking || disposed) return;
        ticking = true;
        ulong revision = syncRevision.Current;
        try
        {
            long now = System.Environment.TickCount64;
            if (!acceptanceTest && !manualPaused && now >= nextScheduleCheck)
            {
                nextScheduleCheck = now + 1000;
                UpdateSchedule();
            }

            if (now >= nextSystemCheck)
            {
                nextSystemCheck = now + 450;
                batteryPaused = store.Settings.PauseBattery &&
                    Forms.SystemInformation.PowerStatus.PowerLineStatus == Forms.PowerLineStatus.Offline;
                if (!acceptanceTest) CheckMemory();
                if (!locked && !displayOff && !sleeping) CheckDesktopWindows();
            }

            if (dirty && now >= nextAttempt && (!memoryPaused || acceptanceTest) && !sleeping)
            {
                dirty = false;
                revision = syncRevision.Current;
                await Synchronize(revision, syncRevision.Capture());
                if (disposed || !syncRevision.IsCurrent(revision)) return;
                synchronizationFailures = 0;
                retryBlocked = false;
                foregroundChanged = true;
                PublishError(null);
            }

            if (outputs.Count > 0 && (foregroundChanged || now >= nextForegroundCheck))
            {
                foregroundChanged = false;
                nextForegroundCheck = now + (locked || displayOff || sleeping ? 250 : 70);
                ReadForeground();
            }

            bool globalPause = !acceptanceTest && (batteryPaused || rulePaused || locked || displayOff || sleeping || manualPaused);
            bool needsAudio = !acceptanceTest && store.Settings.AudioReactive && !locked && !sleeping && !displayOff &&
                (audioPreviews > 0 || !globalPause && outputs.Any(pair => pair.Value.Interactive && !covered.Contains(pair.Key)));
            if (needsAudio) audio.Start();
            else audio.Dispose();
            int interval = outputs.Count == 0 ? 500 : locked || displayOff || sleeping ? 250 : 30;
            if (timer.Interval.TotalMilliseconds != interval) timer.Interval = TimeSpan.FromMilliseconds(interval);
            if (outputs.Count == 0) return;
            var point = globalPause || !outputs.Values.Any(output => output.Interactive) ? System.Drawing.Point.Empty : Desktop.Pointer;
            foreach ((string target, Output output) in outputs.ToArray())
            {
                if (disposed) break;
                var bounds = output.Bounds;
                var playback = WallpaperPlayback.ForOutput(acceptanceTest, globalPause, covered.Contains(target), locked, displayOff, sleeping);
                bool wasPaused = output.Surface.PlaybackPaused;
                await output.Surface.Update(acceptanceTest ? testSettings : store.Settings, playback.Paused,
                    output.Interactive ? Math.Clamp((point.X - bounds.Left) / (double)bounds.Width, 0, 1) : .5,
                    output.Interactive ? Math.Clamp((point.Y - bounds.Top) / (double)bounds.Height, 0, 1) : .5,
                    output.Interactive ? audio.Level : 0, suspendForPower: playback.Suspend);
                if (wasPaused && !output.Surface.PlaybackPaused)
                {
                    uint elapsed = unchecked((uint)Environment.TickCount - foregroundEventTime);
                    string latency = foregroundEventTime != 0 && elapsed <= 2000 ? $", WinEvent → команда {elapsed} мс" : "";
                    sceneLog.Write($"Возобновление {target}, HWND {Desktop.Handle(output.Handle)}{latency}.");
                }
            }
        }
        catch (Exception error) when (!disposed)
        {
            if (!syncRevision.IsCurrent(revision))
            {
                if (error is not OperationCanceledException)
                    sceneLog.Write("Ошибка прежнего назначения не влияет на новую попытку: " + error.Message);
                return;
            }
            synchronizationFailures++;
            PublishError($"{stage} {error.Message}");
            if (!syncRevision.IsCurrent(revision)) return;
            if (synchronizationFailures >= MaximumSynchronizationAttempts)
            {
                dirty = false;
                retryBlocked = true;
                stage = $"Применение остановлено после {MaximumSynchronizationAttempts} неудачных попыток. Нажмите «Применить» или «Перезапустить движок» для новой попытки.";
                sceneLog.Write(stage);
                StateChanged?.Invoke();
            }
            else
            {
                dirty = true;
                nextAttempt = System.Environment.TickCount64 + synchronizationFailures * 5000;
                stage = $"Повторная попытка {synchronizationFailures + 1}/{MaximumSynchronizationAttempts} через {synchronizationFailures * 5} с.";
                StateChanged?.Invoke();
            }
        }
        catch (Exception) when (disposed) { }
        finally { ticking = false; }
    }

    private void CheckDesktopWindows()
    {
        if (retryBlocked) return;
        foreach (var output in outputs.Values)
        {
            if (output.Surface.Failed)
            {
                if (output.Surface.Failure is { } failure) PublishError(failure);
                int previousFailures = rendererRecovery.Failures;
                bool exhausted = rendererRecovery.RecordFailure(output.Surface);
                if (rendererRecovery.Failures != previousFailures)
                    sceneLog.Write($"Отказ рендерера {output.Id}: {rendererRecovery.Failures}/{RendererRecoveryBudget.MaximumFailures}.");
                if (exhausted)
                {
                    dirty = false;
                    retryBlocked = true;
                    stage = $"Автоматическое восстановление остановлено после {RendererRecoveryBudget.MaximumFailures} отказов рендерера. Нажмите «Применить» или «Перезапустить движок» для новой попытки.";
                    foreach (var failed in outputs.Where(pair => pair.Value.Surface.Failed).ToArray())
                    {
                        outputs.Remove(failed.Key);
                        failed.Value.Close();
                    }
                    PublishError(stage);
                    return;
                }
                Invalidate();
                continue;
            }
            if (!Desktop.IsWindow(output.Handle))
            {
                Invalidate();
                continue;
            }

            try { DesktopShell.Verify(output.Host, output.Handle, output.Bounds); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                try
                {
                    DesktopShell.RestorePosition(output.Host, output.Handle, output.Bounds);
                    sceneLog.Write($"Позиция HWND {Desktop.Handle(output.Handle)} восстановлена: {error.Message}");
                }
                catch (Exception restoreError) when (restoreError is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    sceneLog.Write($"Слой Explorer изменился. HWND {Desktop.Handle(output.Handle)}: {restoreError.Message}");
                    restartDesktop = true;
                    Invalidate();
                }
            }
        }
    }

    private void PublishError(string? message)
    {
        if (lastError == message) return;
        lastError = message;
        if (message is not null) sceneLog.Write(message);
        StateChanged?.Invoke();
    }

    private async Task Synchronize(ulong revision, WallpaperSyncRevision.Attempt attempt)
    {
        IEnumerable<KeyValuePair<string, string>> assignments = acceptanceTest
            ? testAssignment is { } test ? [new(test.Target, test.Item.Id)] : []
            : store.Settings.Assignments;
        var screens = Forms.Screen.AllScreens.ToDictionary(screen => screen.DeviceName, screen => screen.Bounds);
        var plan = DesktopAssignments.Resolve(assignments, screens, Forms.SystemInformation.VirtualScreen, store.Find);
        var desired = plan.Outputs;
        if (plan.Notice is not null) sceneLog.Write(plan.Notice);

        stage = "Поиск окна Explorer.";
        IReadOnlyList<DesktopShell.Host> hosts = desired.Count == 0 ? [] : DesktopShell.FindHosts(sceneLog.Write);
        if (hosts.Count > 1 && DesktopSystem.ReadAttachmentPreference() is { } preferred &&
            hosts.Any(candidate => candidate.Method == preferred))
        {
            hosts = hosts.OrderByDescending(candidate => candidate.Method == preferred).ToArray();
            sceneLog.Write("Приоритет по последней экранной проверке DirectX: " + preferred);
        }
        hostDetails = hosts.Count == 0 ? "Подходящие окна Explorer не обнаружены." : string.Join(Environment.NewLine, hosts);
        bool reopen = restartDesktop;
        restartDesktop = false;
        foreach ((string key, Output output) in outputs.ToArray())
        {
            if (reopen || output.Diagnostic != acceptanceTest || !hosts.Contains(output.Host) ||
                !desired.TryGetValue(key, out var wanted) || wanted.Item.Id != output.Id ||
                wanted.Bounds != output.Bounds || output.Surface.Failed || !Desktop.IsWindow(output.Handle))
            {
                outputs.Remove(key);
                sceneLog.Write($"Закрытие окна {Desktop.Handle(output.Handle)}: перезапуск={reopen}, " +
                    $"слой доступен={hosts.Contains(output.Host)}, ошибка рендерера={output.Surface.Failed}, монитор/назначение={key}.");
                output.Close();
            }
        }
        if (desired.Count == 0)
        {
            stage = plan.Notice ?? "Экран не назначен.";
            StateChanged?.Invoke();
            return;
        }
        sceneLog.Write(hostDetails);
        if (hosts.Count == 0) throw new InvalidOperationException("Слой рабочего стола Explorer недоступен. " + hostDetails);
        stage = "Подготовка среды WebView2.";
        sceneLog.Write(stage);
        var initialization = EnvironmentTask();
        await attempt.WaitAsync(initialization, DesktopProbe.EnvironmentTimeout);
        if (disposed || !syncRevision.IsCurrent(revision)) return;
        var webEnvironment = await initialization;
        sceneLog.Write("WebView2: " + webEnvironment.BrowserVersionString);
        var loadErrors = new List<string>();
        foreach ((string key, var wanted) in desired)
        {
            if (disposed || !syncRevision.IsCurrent(revision)) return;
            if (outputs.ContainsKey(key)) continue;
            try { await OpenOutput(key, wanted, hosts, webEnvironment, revision, attempt); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                or ArgumentException or COMException or TimeoutException or System.ComponentModel.Win32Exception)
            {
                if (disposed) return;
                loadErrors.Add($"{key}: {error.Message}");
            }
        }
        if (disposed || !syncRevision.IsCurrent(revision)) return;
        if (loadErrors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, loadErrors));
        stage = plan.Notice ?? "WebView2 и окна заднего плана готовы. Фактические пиксели проверяются отдельным тестом.";
        StateChanged?.Invoke();
    }

    private async Task OpenOutput(string key, (Wallpaper Item, Rectangle Bounds) wanted,
        IReadOnlyList<DesktopShell.Host> hosts, CoreWebView2Environment webEnvironment, ulong revision,
        WallpaperSyncRevision.Attempt attempt)
    {
        stage = $"Привязка окна к рабочему столу для {key}.";
        HwndSource? window = null;
        DesktopShell.Host selected = default;
        var failures = new List<string>();
        foreach (var candidate in hosts)
        {
            try
            {
                sceneLog.Write("Проверка привязки: " + candidate);
                window = Desktop.CreateChild(candidate, wanted.Bounds, sceneLog.Write);
                selected = candidate;
                break;
            }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                string failure = candidate.Method + ": " + error.Message;
                failures.Add(failure);
                sceneLog.Write(failure);
            }
        }
        if (window is null)
            throw new InvalidOperationException("Все попытки привязки отклонены: " + string.Join(" | ", failures));
        var surface = new Surface(window.Handle, wanted.Bounds.Size, sceneLog.Write);
        var output = new Output(window, selected, surface, wanted.Item.Id, wanted.Bounds,
            wanted.Item.Kind == "HTML" && wanted.Item.Details.Unsupported is null, acceptanceTest);
        try
        {
            outputs.Add(key, output);
            stage = "Загрузка " + wanted.Item.Kind + " для " + key + ".";
            sceneLog.Write($"Создано окно {Desktop.Handle(window.Handle)}, {wanted.Bounds}.");
            var startup = surface.Open(webEnvironment, wanted.Item);
            WallpaperSyncRevision.ObserveFault(startup);
            await attempt.WaitAsync(startup, DesktopProbe.SurfaceTimeout);
            if (disposed) return;
            if (!syncRevision.IsCurrent(revision))
            {
                CloseOwnOutput();
                return;
            }
            stage = $"Проверка окна Explorer для {key}.";
            DesktopShell.Verify(output.Host, output.Handle, wanted.Bounds);
            output.AttachmentVerified = true;
            sceneLog.Write($"Win32 подтвердил родителя, видимость и границы окна {Desktop.Handle(output.Handle)}; WebView2 подтвердил готовность {wanted.Item.Kind}.");
        }
        catch (Exception error)
        {
            CloseOwnOutput();
            if (disposed || !syncRevision.IsCurrent(revision)) throw;
            throw new InvalidOperationException($"Экран {key}, этап «{surface.StartupStage}»: {error.Message}", error);
        }

        void CloseOwnOutput()
        {
            if (outputs.TryGetValue(key, out var current) && ReferenceEquals(current, output))
            {
                outputs.Remove(key);
                output.Close();
            }
        }
    }

    public string Diagnostics()
    {
        string browser = environment switch
        {
            null => "ещё не создан",
            { IsCompletedSuccessfully: true } => environment.Result.BrowserVersionString,
            { IsFaulted: true } => "ошибка запуска",
            { IsCanceled: true } => "создание отменено",
            _ => "создаётся"
        };
        var lines = new List<string>
        {
            "Сборка LiveDesk Engine: " + BuildVersion,
            "Windows: " + RuntimeInformation.OSDescription,
            "WebView2: " + browser,
            "Движок: " + stage,
            $"Повторные попытки синхронизации: {synchronizationFailures}/{MaximumSynchronizationAttempts}; автоматический повтор заблокирован={retryBlocked}.",
            $"Отказы рендерера: {rendererRecovery.Failures}/{RendererRecoveryBudget.MaximumFailures} с последнего ручного сброса.",
            hostDetails,
            DesktopSystem.AnimationStatus(),
            DesktopSystem.ConcurrentWallpapers(),
            "GPU: WebView2 выбирает графический адаптер автоматически. Аппаратное ускорение не подтверждено.",
            $"Пауза: вручную={manualPaused}, лимит памяти={memoryPaused}, аккумулятор={batteryPaused}, блокировка={locked}, экран выключен={displayOff}, правило приложения={rulePaused}, перекрыто экранов={covered.Count}.",
            "Последняя ошибка: " + (lastError ?? "нет")
        };
        foreach ((string target, Output output) in outputs)
            lines.Add($"{target}: обои {output.Id}, {output.Host.Method}, HWND {Desktop.Handle(output.Handle)}, " +
                $"{output.Bounds}, этап WebView2: {output.Surface.StartupStage}, документ готов={output.Surface.Ready}, " +
                $"привязка проверена={output.AttachmentVerified}, " +
                $"приостановлено={output.Surface.IsSuspended}");
        var displays = Forms.Screen.AllScreens.Select(screen => $"{screen.DeviceName} {screen.Bounds}");
        lines.Add("Подключённые экраны: " + string.Join(", ", displays));
        if (testAssignment is { } test)
            lines.Add($"Диагностическое назначение: {test.Target} → {test.Item.Id}");
        if (store.Settings.Assignments.Count == 0) lines.Add("Сохранённых назначений нет.");
        foreach (var assignment in store.Settings.Assignments)
            lines.Add($"Сохранённое назначение: {assignment.Key} → {assignment.Value}");
        lines.Add("Готовность документа и HWND не подтверждает видимость. Для проверки пикселей запустите тест рабочего стола.");
        if (outputs.Count == 0) lines.Add("Активных окон рендеринга нет.");
        return string.Join(Environment.NewLine, lines);
    }

    public void LogDiagnostic(string message) => sceneLog.Write(message);

    public void Restart()
    {
        syncRevision.Supersede();
        restartDesktop = true;
        lastError = null;
        synchronizationFailures = 0;
        rendererRecovery.Reset();
        retryBlocked = false;
        dirty = false;
        Invalidate();
        sceneLog.Write("Ручной перезапуск рендерера.");
        stage = "Запрошен перезапуск рендерера.";
        StateChanged?.Invoke();
    }

    public void BeginAcceptanceTest(bool active)
    {
        syncRevision.Supersede();
        acceptanceTest = active;
        testAssignment = null;
        if (!active)
        {
            foreach (var (target, output) in outputs.Where(pair => pair.Value.Diagnostic).ToArray())
            {
                outputs.Remove(target);
                output.Close();
            }
        }
        synchronizationFailures = 0;
        rendererRecovery.Reset();
        retryBlocked = false;
        dirty = false;
        Invalidate();
    }

    public void AssignAcceptanceTest(string target, Wallpaper item)
    {
        if (!acceptanceTest) throw new InvalidOperationException("Диагностический тест не запущен.");
        syncRevision.Supersede();
        testAssignment = (target, item);
        lastError = null;
        synchronizationFailures = 0;
        rendererRecovery.Reset();
        retryBlocked = false;
        dirty = false;
        Invalidate();
    }

    public async Task WaitUntilReady(DesktopProbe.Target target, Wallpaper item, Action verifyTarget, CancellationToken token)
    {
        long end = Environment.TickCount64 + DesktopProbe.ReadyTimeoutMilliseconds;
        while (Environment.TickCount64 < end)
        {
            token.ThrowIfCancellationRequested();
            verifyTarget();
            if (outputs.TryGetValue(target.DeviceName, out var output) && output.Diagnostic &&
                output.Id == item.Id && output.Bounds == target.Bounds &&
                output.AttachmentVerified && output.Surface.Ready && !output.Surface.Failed)
            {
                DesktopShell.Verify(output.Host, output.Handle, output.Bounds);
                return;
            }
            if (lastError is not null) throw new InvalidOperationException(lastError);
            await Task.Delay(150, token);
        }
        throw new TimeoutException("Движок не подтвердил готовность окна обоев.");
    }

    private void ReadForeground()
    {
        var settings = store.Settings;
        Rectangle? foreground = Desktop.Foreground(out uint processId);
        rulePaused = false;
        covered = [];
        if (foreground is not { } bounds || processId == 0 || processId == System.Environment.ProcessId) return;
        if (!string.IsNullOrWhiteSpace(settings.PausedApps))
        {
            try
            {
                using var process = Process.GetProcessById((int)processId);
                rulePaused = settings.PausedApps.Split([',', ';', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Any(name => name.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                        name.Equals(process.ProcessName + ".exe", StringComparison.OrdinalIgnoreCase));
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
        if (!settings.PauseFullscreen && !settings.PauseCovered) return;
        var monitors = Forms.Screen.AllScreens.Select(screen => (screen.Bounds, screen.WorkingArea)).ToArray();
        foreach ((string target, Output output) in outputs)
            if (WallpaperPlayback.Covered(bounds, output.Bounds, monitors, settings.PauseFullscreen, settings.PauseCovered))
                covered.Add(target);
    }

    public IReadOnlyCollection<uint> ProcessIds()
    {
        var ids = new HashSet<uint> { (uint)System.Environment.ProcessId };
        if (environment is { IsCompletedSuccessfully: true })
        {
            try
            {
                foreach (var info in environment.Result.GetProcessInfos()) ids.Add((uint)info.ProcessId);
            }
            catch (InvalidOperationException) { }
            catch (COMException) { }
        }
        return ids;
    }

    private void CheckMemory()
    {
        int limit = store.Settings.MemoryLimitMb;
        if (limit <= 0 || memoryPaused || outputs.Count == 0) return;
        if (Usage.ReadMemory(ProcessIds()) <= limit * 1024L * 1024) return;
        memoryPaused = true;
        manualPaused = true;
        foreach (var output in outputs.Values) output.Close();
        outputs.Clear();
        sceneLog.Write(WallpaperPlayback.MemoryLimitMessage);
        StateChanged?.Invoke();
    }

    private void UpdateSchedule()
    {
        var active = Rotation.Select(store.Settings.Schedules, DateTime.Now);
        var targets = active.Select(item => item.Entry.Target).ToHashSet();
        foreach (string target in activeSchedules.Keys.Where(target => !targets.Contains(target)).ToArray())
            activeSchedules.Remove(target);
        foreach (var selection in active)
        {
            string target = selection.Entry.Target;
            string key = $"{selection.Entry.Name}|{selection.Started:O}|{selection.Index}|{selection.Id}";
            if (activeSchedules.TryGetValue(target, out var current) && current == key) continue;
            if (store.Find(selection.Id) is { CanApply: true } wallpaper)
            {
                Apply(target, wallpaper, manual: false);
                activeSchedules[target] = key;
            }
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        syncRevision.Supersede();
        timer.Stop();
        foreach (nint hook in foregroundHooks)
            if (hook != 0) UnhookWinEvent(hook);
        audio.Dispose();
        foreach (var output in outputs.Values) output.Close();
        outputs.Clear();
        notifications?.RemoveHook(Message);
        if (powerCookie != 0) UnregisterPowerSettingNotification(powerCookie);
        WTSUnRegisterSessionNotification(messageWindow);
        UnregisterHotKey(messageWindow, 1);
        UnregisterHotKey(messageWindow, 2);
    }

    private delegate void WinEventCallback(nint hook, uint type, nint window, int objectId, int childId, uint thread, uint time);
    [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventCallback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] private static extern nint RegisterPowerSettingNotification(nint window, in Guid guid, uint flags);
    [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(nint registration);
    [DllImport("wtsapi32.dll")] private static extern bool WTSRegisterSessionNotification(nint window, uint flags);
    [DllImport("wtsapi32.dll")] private static extern bool WTSUnRegisterSessionNotification(nint window);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window, int id);
}
