using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using LiveDeskEngine.Library;
using System.Text.Json;
using System.Windows;

namespace LiveDeskEngine.Engine;

internal sealed class Surface : IDisposable
{
    private const string Bridge = """
        (() => {
          if (window.top !== window) return;
          let state = {paused:false, fps:60, quality:1, speed:1, x:.5, y:.5, audio:0, volume:0};
          let previousPaused = false;
          let playing = new WeakSet();
          let activeAnimations = new WeakSet();
          Object.defineProperty(window, 'liveDesk', {get: () => Object.freeze({...state})});
          const requestFrame = window.requestAnimationFrame.bind(window);
          const cancelFrame = window.cancelAnimationFrame.bind(window);
          const frames = new Map();
          let frameId = 0;
          function queueFrame(entry) {
            entry.native = requestFrame(time => {
              entry.native = null;
              if (state.paused) return;
              frames.delete(entry.id);
              entry.callback.call(window, time);
            });
          }
          window.requestAnimationFrame = function(callback) {
            if (typeof callback !== 'function') throw new TypeError('Expected an animation callback');
            const entry = {id: ++frameId, callback, native: null};
            frames.set(entry.id, entry);
            if (!state.paused) queueFrame(entry);
            return entry.id;
          };
          window.cancelAnimationFrame = function(id) {
            const entry = frames.get(Number(id));
            if (!entry) return;
            if (entry.native !== null) cancelFrame(entry.native);
            frames.delete(entry.id);
          };
          window.chrome.webview.addEventListener('message', ({data}) => {
            if (typeof data.paused !== "boolean") return;
            const next = data.paused !== state.paused || data.volume !== state.volume ||
                         data.speed !== state.speed || data.brightness !== state.brightness ||
                         data.contrast !== state.contrast || data.saturation !== state.saturation;
            state = data;
            if (data.paused !== previousPaused) {
              for (const entry of frames.values()) {
                if (data.paused && entry.native !== null) {
                  cancelFrame(entry.native);
                  entry.native = null;
                } else if (!data.paused && entry.native === null) queueFrame(entry);
              }
              for (const animation of document.getAnimations()) {
                if (data.paused && animation.playState === 'running') { activeAnimations.add(animation); animation.pause(); }
                if (!data.paused && activeAnimations.has(animation) && animation.playState === 'paused') animation.play();
              }
              if (!data.paused) activeAnimations = new WeakSet();
            }
            if (next && document.documentElement) {
              document.documentElement.style.filter = `brightness(${state.brightness}) contrast(${state.contrast}) saturate(${state.saturation})`;
              update();
            }
            window.dispatchEvent(new CustomEvent('livedesk', {detail: window.liveDesk}));
          });
          function update() {
            for (const media of document.querySelectorAll('video,audio')) {
              media.volume = state.volume;
              media.muted = state.volume === 0;
              media.playbackRate = state.speed;
              if (state.paused && !media.paused) { playing.add(media); media.pause(); }
              if (!state.paused && previousPaused && playing.has(media)) media.play().catch(() => {});
            }
            if (!state.paused) playing = new WeakSet();
            previousPaused = state.paused;
          }
          document.addEventListener('DOMContentLoaded', update);
        })();
        """;

    private const string Player = """
        <!doctype html><html><head><meta charset="utf-8">__POLICY__
        <style>html,body{margin:0;width:100%;height:100%;overflow:hidden;background:#090811}video,img,canvas{width:100%;height:100%;object-fit:cover}p{font:16px system-ui;color:#ded5ff;text-align:center}</style>
        </head><body><script>
        const params = new URL(location.href).searchParams;
        const source = params.get('asset');
        async function addAnimatedImage(type) {
          const enabled = type === 'image/gif' ? params.get('gif') === '1' : params.get('animated') === '1';
          if (!globalThis.ImageDecoder || !enabled || !await ImageDecoder.isTypeSupported(type))
            return false;
          const response = await fetch(encodeURIComponent(source));
          if (!response.ok || !response.body) return false;
          const decoder = new ImageDecoder({type, data:response.body});
          try {
            await decoder.tracks.ready;
            const track = decoder.tracks.selectedTrack;
            if (!track?.animated) { decoder.close(); return false; }
            const canvas = document.createElement('canvas');
            const context = canvas.getContext('2d', {alpha:false});
            if (!context) { decoder.close(); return false; }
            let index = 0, repeated = 0, timer = null, rendering = false, ended = false;
            let due = 0, remaining = 0;
            function draw(image) {
              try {
                if (canvas.width !== image.displayWidth) canvas.width = image.displayWidth;
                if (canvas.height !== image.displayHeight) canvas.height = image.displayHeight;
                context.drawImage(image, 0, 0);
                return Math.max(20, image.duration ? image.duration / 1000 : 100);
              } finally { image.close(); }
            }
            function schedule() {
              if (ended || rendering || timer !== null || window.liveDesk?.paused) return;
              due = performance.now() + remaining;
              timer = setTimeout(advance, remaining);
            }
            async function advance() {
              timer = null;
              if (window.liveDesk?.paused) return;
              if (decoder.complete && index >= track.frameCount) {
                if (repeated >= track.repetitionCount) { ended = true; decoder.close(); return; }
                repeated++;
                index = 0;
              }
              rendering = true;
              try {
                const {image} = await decoder.decode({frameIndex:index});
                if (ended) { image.close(); return; }
                if (window.liveDesk?.paused) { image.close(); remaining = 0; return; }
                remaining = draw(image);
                index++;
              } catch {
                if (!ended) {
                  ended = true;
                  decoder.close(); // keep the last valid frame if a later frame fails
                }
              } finally { rendering = false; schedule(); }
            }
            const {image} = await decoder.decode({frameIndex:0});
            remaining = draw(image);
            index = 1;
            canvas.dataset.ready = 'true';
            document.body.append(canvas);
            window.addEventListener('livedesk', () => {
              if (!window.liveDesk.paused) schedule();
              else if (timer !== null) {
                clearTimeout(timer);
                timer = null;
                remaining = Math.max(0, due - performance.now());
              }
            });
            window.addEventListener('pagehide', () => {
              if (ended) return;
              ended = true;
              if (timer !== null) { clearTimeout(timer); timer = null; }
              decoder.close();
            }, {once:true});
            schedule();
            return true;
          } catch { decoder.close(); return false; }
        }
        async function load() {
          if (!/^[^/\\]+\.(mp4|mov|webm|png|jpe?g|webp|bmp|gif)$/i.test(source || '')) return;
          if (/\.gif$/i.test(source)) {
            try { if (await addAnimatedImage('image/gif')) return; } catch {}
          }
          if (/\.webp$/i.test(source)) {
            try { if (await addAnimatedImage('image/webp')) return; } catch {}
          }
          const movie = /\.(mp4|mov|webm)$/i.test(source);
          const media = document.createElement(movie ? 'video' : 'img');
          if (movie) {
            media.loop = true; media.autoplay = true; media.muted = true; media.playsInline = true;
          }
          media.addEventListener('error', () => {
            media.remove();
            const note = document.createElement('p');
            note.textContent = 'Неподдерживаемый или повреждённый файл';
            document.body.append(note);
          });
          media.src = encodeURIComponent(source);
          document.body.append(media);
        }
        load();
        </script></body></html>
        """;

    private readonly WebView2? view;
    private readonly nint parent;
    private readonly System.Drawing.Size size;
    private CoreWebView2Controller? controller;
    private readonly Action<string>? log;

    public Surface(Action<string>? log = null)
    {
        this.log = log;
        view = new() { DefaultBackgroundColor = System.Drawing.Color.FromArgb(9, 8, 17) };
    }

    public Surface(nint parent, System.Drawing.Size size, Action<string>? log = null)
    {
        this.parent = parent;
        this.size = size;
        this.log = log;
    }

    private readonly string origin = "https://wall-" + Guid.NewGuid().ToString("N") + ".livedesk.invalid";
    private CoreWebView2? core;
    private bool disposed;
    private bool suspended;
    private bool busy;
    private SurfaceState? lastMessage;
    private readonly record struct SurfaceState(bool Paused, string Language, int Fps, double Quality, double Speed,
        double Brightness, double Contrast, double Saturation, double Volume, double X, double Y, double Audio);
    private string? lastProject;
    private bool navigated;
    public FrameworkElement View => view ?? throw new InvalidOperationException("У нативного рендерера нет WPF-контрола.");
    public bool Failed { get; private set; }
    public bool Ready { get; private set; }
    public string StartupStage { get; private set; } = "Подготовка файла обоев";

    private void SetStartupStage(string value)
    {
        StartupStage = value;
        if (log is null) return;
        string target = view is null ? $"WebView2, HWND {Desktop.Handle(parent)}" : "WebView2";
        log($"{target}: {value}.");
    }
    public string? Failure { get; private set; }
    public bool IsSuspended => suspended;
    public bool PlaybackPaused => lastMessage is { Paused: true };
    private readonly TaskCompletionSource<bool> navigation = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task<CoreWebView2Environment> CreateEnvironment(string root)
    {
        var options = new CoreWebView2EnvironmentOptions(
            "--autoplay-policy=no-user-gesture-required --disable-background-networking --force-webrtc-ip-handling-policy=disable_non_proxied_udp --host-resolver-rules=\"MAP * ~NOTFOUND\"");
        return await CoreWebView2Environment.CreateAsync(null, Path.Combine(root, "WebView2"), options);
    }

    public async Task Open(CoreWebView2Environment environment, Wallpaper item)
    {
        if (!File.Exists(item.File)) throw new FileNotFoundException("Wallpaper file is missing.", item.File);
        string folder = Path.GetDirectoryName(item.File)!;
        bool usePlayer = item.Kind != "HTML";
        string entry = Uri.EscapeDataString(Path.GetFileName(item.File));
        if (usePlayer)
        {
            string extension = Path.GetExtension(item.File);
            string player = extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ? "__livedesk_player_143.html"
                : extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase) ? "__livedesk_player_142.html" : "__livedesk_player_141.html";
            string playerPath = Path.Combine(folder, player);
            if (!File.Exists(playerPath))
                File.WriteAllText(playerPath, Player.Replace("__POLICY__", WallpaperPolicy.ContentSecurityPolicy));
            entry = player + "?asset=" + entry;
            if (item.Kind == "GIF" && new FileInfo(item.File).Length <= 32 * 1024 * 1024) entry += "&gif=1";
            if (extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) && new FileInfo(item.File).Length <= 32 * 1024 * 1024)
                entry += "&animated=1";
        }
        SetStartupStage("Создание контроллера");
        if (view is not null)
        {
            await view.EnsureCoreWebView2Async(environment);
            if (disposed) return;
            core = view.CoreWebView2;
        }
        else
        {
            CoreWebView2Controller created = await environment.CreateCoreWebView2ControllerAsync(parent);
            if (disposed) { created.Close(); return; }
            controller = created;
            controller.Bounds = new System.Drawing.Rectangle(System.Drawing.Point.Empty, size);
            controller.IsVisible = true;
            controller.NotifyParentWindowPositionChanged();
            core = controller.CoreWebView2;
        }
        SetStartupStage("Настройка контроллера и ограничений безопасности");
        var settings = core.Settings;
        settings.AreHostObjectsAllowed = false;
        settings.AreDevToolsEnabled = false;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.IsStatusBarEnabled = false;
        core.Profile.IsPasswordAutosaveEnabled = false;
        core.Profile.IsGeneralAutofillEnabled = false;
        string entryUrl = origin + "/" + entry;
        var entryAddress = new Uri(entryUrl);
        core.NavigationStarting += (_, e) => e.Cancel = !Uri.TryCreate(e.Uri, UriKind.Absolute, out var address) ||
            address != entryAddress || !Allowed(e.Uri);
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.FrameNavigationStarting += (_, e) => e.Cancel = true;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => { e.Cancel = true; e.Handled = true; };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false; };
        core.ProcessFailed += (_, e) =>
        {
            log?.Invoke($"WebView2: {e.ProcessFailedKind} ({e.Reason}), HWND {Desktop.Handle(parent)}.");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited or CoreWebView2ProcessFailedKind.RenderProcessExited)
            {
                Failed = true;
                Failure = $"WebView2: {e.ProcessFailedKind} ({e.Reason})";
                navigation.TrySetException(new InvalidOperationException(Failure));
            }
        };
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All, CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Allowed(e.Request.Uri))
                e.Response = environment.CreateWebResourceResponse(null, 403, "Forbidden", "");

        };
        core.SetVirtualHostNameToFolderMapping(new Uri(origin).Host, folder, CoreWebView2HostResourceAccessKind.Deny);
        core.NavigationCompleted += (_, e) =>
        {
            if (!navigation.Task.IsCompleted && !e.IsSuccess)
            {
                Failed = true;
                Failure = $"WebView2: загрузка обоев не завершилась ({e.WebErrorStatus}, HTTP {e.HttpStatusCode}).";
                navigation.TrySetException(new InvalidOperationException(Failure));
            }
            if (e.IsSuccess) navigation.TrySetResult(true);
            lastMessage = null;
            lastProject = null;
            navigated = e.IsSuccess;
        };
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge);
        if (disposed) return;
        SetStartupStage("Загрузка локального документа");
        core.Navigate(entryUrl);
        await navigation.Task.WaitAsync(TimeSpan.FromSeconds(15));
        if (disposed) return;
        SetStartupStage("Проверка готовности " + item.Kind);
        await ConfirmDocument(item.Kind);
        if (disposed) return;
        if (Failed) throw new InvalidOperationException(Failure ?? "Ошибка WebView2 при загрузке.");
        Ready = true;
        SetStartupStage("Рендерер подтвердил готовность документа");
    }

    private async Task ConfirmDocument(string kind)
    {
        long end = Environment.TickCount64 + 6000;
        string script = kind switch
        {
            "Video" => "(() => {const e=document.querySelector('video');return e?.readyState >= 2 && e.videoWidth > 0;})()",
            "GIF" or "Image" => "(() => {const e=document.querySelector('img');return !!document.querySelector('canvas[data-ready]') || (!!e?.complete && e.naturalWidth > 0);})()",
            _ => "document.readyState !== 'loading' && innerWidth > 0 && innerHeight > 0"
        };
        while (!disposed && core is not null && Environment.TickCount64 < end)
        {
            if (await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(3)) == "true") return;
            await Task.Delay(150);
        }
        if (!disposed) throw new InvalidOperationException($"WebView2 не подтвердил готовность {kind}. Для видео проверьте видеокодек.");
    }


    public void SendProject(string json)
    {
        if (disposed || Failed || !navigated || core is null || lastProject == json) return;
        core.PostWebMessageAsJson(json);
        lastProject = json;
    }

    private bool Allowed(string address) => Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        uri.GetLeftPart(UriPartial.Authority).Equals(origin, StringComparison.OrdinalIgnoreCase) &&
        string.IsNullOrEmpty(uri.UserInfo);

    public async Task Update(Settings settings, bool shouldPause, double x, double y, double audio, bool suspendForPower = false)
    {
        if (core is null || disposed || busy || Failed || !navigated) return;
        busy = true;
        try
        {
            if ((!shouldPause || !suspendForPower) && suspended)
            {
                core.Resume();
                log?.Invoke($"Выход из глубокой паузы WebView2, HWND {Desktop.Handle(parent)}.");
                suspended = false;
                SetVisible(true);
            }
            var state = new SurfaceState(shouldPause, settings.Language, settings.Fps, settings.Quality, settings.Speed,
                settings.Brightness, settings.Contrast, settings.Saturation, settings.Volume,
                Math.Round(x, 3), Math.Round(y, 3), Math.Round(audio, 3));
            if (!suspended && state != lastMessage)
            {
                core.PostWebMessageAsJson(JsonSerializer.Serialize(state, JsonSerializerOptions.Web));
                lastMessage = state;
            }
            if (shouldPause && suspendForPower && !suspended)
            {
                SetVisible(false);
                suspended = await core.TrySuspendAsync();
                if (!suspended) SetVisible(true);
                else log?.Invoke($"Глубокая пауза WebView2, HWND {Desktop.Handle(parent)}.");
            }
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!disposed) { Failed = true; Failure = "WebView2: " + error.Message; }
        }
        finally { busy = false; }
    }

    private void SetVisible(bool value)
    {
        if (controller is not null) controller.IsVisible = value;
        else if (view is not null) view.Visibility = value ? Visibility.Visible : Visibility.Hidden;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { core?.ClearVirtualHostNameToFolderMapping(new Uri(origin).Host); }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        navigation.TrySetCanceled();
        try { controller?.Close(); }
        catch (InvalidOperationException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        view?.Dispose();
    }
}
