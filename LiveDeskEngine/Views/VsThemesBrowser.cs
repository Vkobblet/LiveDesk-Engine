using System.Windows;
using System.Windows.Controls;
using LiveDeskEngine.Library;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace LiveDeskEngine.Views;

internal sealed class VsThemesBrowser : Window
{
    private readonly WebView2 web = new();
    private readonly TaskCompletionSource<string> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly string folder;
    private readonly IProgress<DownloadProgress> progress;
    private readonly CancellationToken token;
    private readonly TextBlock status = new() { Margin = new Thickness(12), Text = "Нажмите кнопку скачивания на странице VSThemes." };
    private CoreWebView2DownloadOperation? download;
    private bool closed;

    private VsThemesBrowser(Window owner, string folder, IProgress<DownloadProgress> progress, CancellationToken token)
    {
        this.folder = folder;
        this.progress = progress;
        this.token = token;
        Owner = owner.IsVisible ? owner : null;
        Title = "Скачивание из VSThemes";
        Width = 1080;
        Height = 780;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var panel = new DockPanel();
        DockPanel.SetDock(status, Dock.Top);
        panel.Children.Add(status);
        panel.Children.Add(web);
        Content = panel;
    }

    public static async Task<string> Download(Window owner, Uri page, string profile, string folder,
        IProgress<DownloadProgress> progress, CancellationToken token)
    {
        var window = new VsThemesBrowser(owner, folder, progress, token);
        using var cancellation = token.Register(() => window.Dispatcher.BeginInvoke(new Action(window.CloseIfOpen)));
        window.Show();
        try
        {
            await window.Initialize(page, profile);
            return await window.done.Task;
        }
        finally { window.CloseIfOpen(); }
    }

    private async Task Initialize(Uri page, string profile)
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, profile);
        if (closed) return;
        await web.EnsureCoreWebView2Async(environment);
        if (closed) return;
        var core = web.CoreWebView2;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsPasswordAutosaveEnabled = false;
        core.NavigationStarting += (_, e) =>
        {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var address) || !VsThemes.IsSafePage(address))
            {
                e.Cancel = true;
                status.Text = "Внешняя страница заблокирована. Для неё используйте обычный браузер.";
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.IsUserInitiated && Uri.TryCreate(e.Uri, UriKind.Absolute, out var address) && VsThemes.IsSafePage(address))
                core.Navigate(address.AbsoluteUri);
        };
        core.PermissionRequested += (_, e) => { e.State = CoreWebView2PermissionState.Deny; e.SavesInProfile = false; };
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.DownloadStarting += StartDownload;
        core.Navigate(page.AbsoluteUri);
    }

    private void StartDownload(object? sender, CoreWebView2DownloadStartingEventArgs e)
    {
        e.Handled = true;
        var operation = e.DownloadOperation;
        string original = Path.GetFileName(e.ResultFilePath);
        string extension = Path.GetExtension(original);
        if (download is not null || token.IsCancellationRequested || !Importer.IsWallpaperDownload(extension) ||
            extension.Equals(".html", StringComparison.OrdinalIgnoreCase) || extension.Equals(".htm", StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(operation.Uri, UriKind.Absolute, out var source) || !VsThemes.IsSafePage(source) ||
            operation.TotalBytesToReceive > Importer.Limit)
        {
            e.Cancel = true;
            status.Text = "Формат, размер или адрес скачивания не поддерживается.";
            return;
        }

        string name = string.IsNullOrWhiteSpace(original) || original.Length > 160 || original.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            ArchiveFiles.IsDeviceName(original) ? "Обои" + extension : original;
        e.ResultFilePath = Path.Combine(folder, name);
        download = operation;
        operation.BytesReceivedChanged += Received;
        operation.StateChanged += DownloadChanged;
    }

    private void Received(object? sender, object args)
    {
        if (closed || download is not { } current) return;
        if (current.BytesReceived > Importer.Limit)
        {
            done.TrySetException(new InvalidDataException("Файл превышает 512 МиБ."));
            current.Cancel();
            return;
        }
        var report = new DownloadProgress(current.BytesReceived, current.TotalBytesToReceive is ulong total && total <= Importer.Limit ? (long)total : null);
        status.Text = report.Percent is double percent ? $"Загрузка: {percent:F0}%" : $"Загружено {current.BytesReceived / 1048576:F0} МиБ";
        progress.Report(report);
    }

    private void DownloadChanged(object? sender, object args)
    {
        if (closed || download is not { } current) return;
        if (current.State == CoreWebView2DownloadState.Completed) done.TrySetResult(current.ResultFilePath);
        if (current.State == CoreWebView2DownloadState.Interrupted &&
            current.InterruptReason is not (CoreWebView2DownloadInterruptReason.ServerNoRange or
                CoreWebView2DownloadInterruptReason.FileHashMismatch or CoreWebView2DownloadInterruptReason.FileTooShort))
            done.TrySetException(new InvalidDataException("Скачивание в браузере прервано."));
    }

    private void CloseIfOpen()
    {
        if (!closed) Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        if (download is { } current)
        {
            current.BytesReceivedChanged -= Received;
            current.StateChanged -= DownloadChanged;
            if (current.State == CoreWebView2DownloadState.InProgress) current.Cancel();
        }
        done.TrySetCanceled();
        web.Dispose();
        base.OnClosed(e);
    }
}
