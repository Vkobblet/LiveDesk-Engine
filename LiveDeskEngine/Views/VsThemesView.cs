using System.Net.Http;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LiveDeskEngine.Library;
using static LiveDeskEngine.MainWindow;

namespace LiveDeskEngine.Views;

internal sealed class VsThemesView : StackPanel
{
    private static readonly Uri Catalog = new("https://vsthemes.org/ru/");
    private readonly MainWindow owner;
    private readonly Store store;
    private readonly Importer importer;
    private readonly ComboBox displays;
    private readonly Action<Wallpaper> apply;
    private readonly TextBox url = new() { MinWidth = 390 };
    private readonly TextBlock title = Label("", 20, true);
    private readonly TextBlock description = Label("");
    private readonly TextBlock notice = Label("");
    private readonly Image poster = new() { MaxHeight = 250, Stretch = Stretch.Uniform };
    private readonly Border preview = new() { Height = 290, Visibility = Visibility.Collapsed, Background = Brushes.Black };
    private readonly ProgressBar bar = new() { Height = 9, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 5, 0, 6) };
    private readonly TextBlock status = Label("");
    private readonly ListBox history = new() { MinHeight = 120, MaxHeight = 245 };
    private readonly Button fetch;
    private readonly Button browse;
    private readonly Button inspect;
    private readonly Button external;
    private readonly Button cancel;
    private CancellationTokenSource? active;

    public VsThemesView(MainWindow owner, Store store, Importer importer, ComboBox displays, Action<Wallpaper> apply)
    {
        this.owner = owner;
        this.store = store;
        this.importer = importer;
        this.displays = displays;
        this.apply = apply;
        var body = new StackPanel();
        Children.Add(body);
        body.Children.Add(Field("Ссылка на страницу или файл обоев VSThemes", url));
        body.Children.Add(Field("Экран для установки", displays));
        var buttons = new WrapPanel();
        fetch = owner.AsyncButton("Скачать и установить", () => Install(browser: false), true);
        browse = owner.AsyncButton("Скачать через браузер", () => Install(browser: true));
        inspect = owner.AsyncButton("Предпросмотр ссылки", Inspect);
        external = owner.AsyncButton("Скачать во внешнем браузере", InstallFromBrowser);
        cancel = owner.Button("Отменить", Cancel);
        buttons.Children.Add(fetch);
        buttons.Children.Add(inspect);
        buttons.Children.Add(browse);
        buttons.Children.Add(external);
        buttons.Children.Add(cancel);
        buttons.Children.Add(owner.Button("Открыть каталог сайта", () =>
            Process.Start(new ProcessStartInfo(Catalog.AbsoluteUri) { UseShellExecute = true })?.Dispose()));
        body.Children.Add(buttons);
        body.Children.Add(bar);
        body.Children.Add(status);

        var detail = Panel();
        var presentation = new StackPanel();
        presentation.Children.Add(title);
        presentation.Children.Add(description);
        presentation.Children.Add(notice);
        presentation.Children.Add(poster);
        presentation.Children.Add(preview);
        detail.Child = presentation;
        body.Children.Add(detail);
        body.Children.Add(Label("История скачанных обоев", 18, true));
        body.Children.Add(history);
        body.Children.Add(owner.Button("Установить выбранные обои", () =>
        {
            if (history.SelectedItem is HistoryRow row) apply(row.Item);
        }));
        history.SelectionChanged += (_, _) =>
        {
            if (history.SelectedItem is HistoryRow row) _ = owner.SafeAsync(() => ShowItem(row.Item));
        };
        RefreshHistory();
        UpdateActions();
        url.TextChanged += (_, _) => UpdateActions();
    }

    private sealed record HistoryRow(Wallpaper Item)
    {
        public override string ToString() => $"{Item.Name}   ·   {Item.Details.DownloadedAt?.ToLocalTime():dd.MM.yyyy HH:mm}";
    }

    private void RefreshHistory()
    {
        history.ItemsSource = store.List().Where(item => item.Details.Source is string source &&
            Uri.TryCreate(source, UriKind.Absolute, out var address) && VsThemes.IsSafePage(address))
            .OrderByDescending(item => item.Details.DownloadedAt).Select(item => new HistoryRow(item)).ToArray();
    }

    private Task pending = Task.CompletedTask;
    private bool closed;
    public Task CloseAsync()
    {
        closed = true;
        active?.Cancel();
        return pending;
    }

    private void Cancel() => active?.Cancel();

    public void Deactivate() => preview.Visibility = Visibility.Collapsed;

    private Uri? Address => Uri.TryCreate(url.Text.Trim(), UriKind.Absolute, out var value) && VsThemes.IsSafePage(value) ? value : null;

    private void UpdateActions()
    {
        bool ready = active is null && Address is not null;
        fetch.IsEnabled = inspect.IsEnabled = browse.IsEnabled = external.IsEnabled = ready;
        url.IsEnabled = displays.IsEnabled = active is null;
        cancel.IsEnabled = active is not null;
    }

    private Task Work(Func<Uri, CancellationToken, Task> action)
    {
        if (closed || active is not null || Address is not { } address) return Task.CompletedTask;
        return pending = Run(address, action);
    }

    private async Task Run(Uri address, Func<Uri, CancellationToken, Task> action)
    {
        using var operation = new CancellationTokenSource();
        active = operation;
        UpdateActions();
        bar.Value = 0;
        bar.IsIndeterminate = true;
        try { await action(address, operation.Token); }
        catch (OperationCanceledException)
        {
            status.Text = operation.IsCancellationRequested ? "Операция отменена." : "Операция завершилась без загрузки или истекло время ожидания.";
        }
        catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            status.Text = error is HttpRequestException ? "Сайт недоступен. Попробуйте скачать обои через окно браузера." : error.Message;
        }
        finally
        {
            bar.IsIndeterminate = false;
            active = null;
            UpdateActions();
        }
    }

    private Task Install(bool browser) => Work(async (address, token) =>
    {
        status.Text = browser ? "Открываю страницу сайта…" : "Ищу ссылку на файл…";
        string? folder = null;
        var report = new Progress<DownloadProgress>(progress =>
        {
            if (active is null || token.IsCancellationRequested) return;
            bar.IsIndeterminate = progress.Percent is null;
            if (progress.Percent is double percent)
            {
                bar.Value = percent;
                status.Text = $"Загрузка: {percent:F0}%";
            }
            else status.Text = $"Загружено: {progress.Received / 1048576.0:F1} МиБ · размер неизвестен";
        });

        try
        {
            Wallpaper item;
            if (browser)
            {
                folder = Path.Combine(store.Root, "Downloads", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(folder);
                string file = await VsThemesBrowser.Download(owner, address, Path.Combine(store.Root, "VsThemesBrowser"),
                    folder, report, token);
                status.Text = "Проверяю скачанный файл и добавляю его в библиотеку…";
                item = await importer.Import(file, address.AbsoluteUri, token);
            }
            else item = await importer.Download(address.AbsoluteUri, report, token);
            await Finish(item, token);
        }
        finally
        {
            if (folder is not null && Directory.Exists(folder))
            {
                try { Directory.Delete(folder, true); }
                catch (IOException) { }
            }
        }
    });

    private Task InstallFromBrowser() => Work(async (address, token) =>
    {
        string folder = Path.Combine(store.Root, "Входящие обои");
        var inbox = new BrowserInbox(folder);
        status.Text = $"Сохраните один файл из браузера в папку {folder}. LiveDesk импортирует его автоматически.";
        Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })?.Dispose();
        Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMinutes(15));
        string selectedFile = await inbox.Wait(deadline.Token);
        status.Text = "Проверяю скачанный файл…";
        await Finish(await importer.Import(selectedFile, address.AbsoluteUri, deadline.Token), deadline.Token);
    });

    private async Task Finish(Wallpaper item, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (item.CanApply) apply(item);
        RefreshHistory();
        bar.Value = 100;
        status.Text = item.CanApply ? "Обои добавлены в библиотеку. Движок проверяет вывод на экран." :
            "Оригинал сохранён в библиотеке. " + item.CompatibilityNotice;
        await ShowItem(item);
    }

    private Task Inspect() => Work(async (address, token) =>
    {
        status.Text = "Получаю описание и изображение…";
        var data = await importer.InspectVsThemes(address, token);
        owner.CloseVsThemesPreview();
        preview.Visibility = Visibility.Collapsed;
        title.Text = data.Title;
        description.Text = data.Description;
        notice.Text = "";
        poster.Source = data.Image is null ? null : Decode(new MemoryStream(data.Image));
        status.Text = "Предпросмотр страницы загружен.";
    });

    private async Task ShowItem(Wallpaper item)
    {
        title.Text = item.Name;
        description.Text = item.Details.Description;
        notice.Text = item.CompatibilityNotice;
        poster.Source = item.PreviewFile is { } path && File.Exists(path) ? Decode(File.OpenRead(path)) : null;
        preview.Visibility = Visibility.Visible;
        await owner.ShowVsThemesPreview(item, preview);
    }

    private static BitmapImage? Decode(Stream stream)
    {
        using (stream)
        {
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 650;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or FormatException) { return null; }
        }
    }
}
