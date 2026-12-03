using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LiveDeskEngine.Engine;
using LiveDeskEngine.Library;
using LiveDeskEngine.Views;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace LiveDeskEngine;

public partial class MainWindow : Window
{
    private readonly Store store;
    private readonly Importer importer;
    private readonly WallpaperEngine engine;
    private readonly Usage usage = new();
    private readonly Forms.NotifyIcon tray;
    private readonly System.Drawing.Icon trayIcon;
    private readonly DispatcherTimer telemetry;
    private readonly DispatcherTimer previewTimer;
    private readonly DispatcherTimer updateTimer;
    private readonly CancellationTokenSource lifetime = new();
    private bool checkingUpdate;
    private Wallpaper? selected;
    private Surface? preview;
    private Border? previewContainer;
    private TextBlock? metrics;
    private EditorView? editor;
    private VsThemesView? vsThemes;
    private TextBox? diagnostics;
    private bool desktopTesting;
    private int page;
    private bool exiting;
    private bool importing;
    private string lastStatus = "";
    private string? nextTarget;

    private static readonly (string Ru, string En)[] Sections =
        [("Главная", "Home"), ("Мои обои", "My wallpapers"), ("Каталог", "Catalog"),
         ("Избранное", "Favorites"), ("Плейлисты", "Playlists"), ("Редактор обоев", "Wallpaper editor"),
         ("Мониторы", "Monitors"), ("Производительность", "Performance"), ("Настройки", "Settings"), ("VSTHEMES", "VSTHEMES"), ("Диагностика", "Diagnostics")];
    private static readonly string[] CategoryRu =
        ["Аниме", "Космос", "Природа", "Автомобили", "Игры", "Киберпанк", "Минимализм", "Абстракции", "Города", "Неон", "Музыкальные визуализаторы", "Интерактивные 3D-сцены"];

    public MainWindow(string[] args)
    {
        InitializeComponent();
        store = new Store();
        importer = new Importer(store, AviConverter.Convert);
        var handle = new WindowInteropHelper(this).EnsureHandle();
        if (Desktop.ApplyBackdrop(handle))
        {
            Background = Brushes.Transparent;
            WindowSurface.Background = new LinearGradientBrush(Color.FromArgb(220, 25, 18, 45),
                Color.FromArgb(223, 15, 23, 43), 40);
        }
        engine = new WallpaperEngine(store, handle);
        engine.StateChanged += RefreshStatus;
        engine.ActivateRequested += Restore;
        engine.TestRequested += () => Dispatcher.BeginInvoke(new Action(RequestDesktopTest));
        engine.NextRequested += () => Safe(Next);
        trayIcon = new System.Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"));
        tray = new Forms.NotifyIcon { Text = "LiveDesk Engine", Icon = trayIcon, Visible = true };
        tray.DoubleClick += (_, _) => Restore();
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await Import(paths);
        };
        telemetry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        telemetry.Tick += (_, _) => UpdateMetrics();
        previewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        previewTimer.Tick += (_, _) => UpdatePreview();
        telemetry.Start();
        updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        updateTimer.Tick += async (_, _) =>
        {
            updateTimer.Interval = TimeSpan.FromHours(6);
            if (store.Settings.AutoUpdate) await SafeAsync(() => CheckUpdate(manual: false));
        };
        updateTimer.Start();
        Render();
    }

    internal string T(string ru, string en) => store.Settings.Language == "ru" ? ru : en;
    private string Category(string key)
    {
        int index = Array.IndexOf(Store.Categories, key);
        return index >= 0 ? T(CategoryRu[index], key) : key;
    }

    private void Restore()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (exiting) return;
        e.Cancel = true;
        ClosePreview();
        editor?.StopPreview();
        Hide();
    }

    private void Exit()
    {
        exiting = true;
        telemetry.Stop();
        updateTimer.Stop();
        lifetime.Cancel();
        vsThemes?.Cancel();
        ClosePreview();
        editor?.Dispose();
        engine.Dispose();
        usage.Dispose();
        tray.Visible = false;
        tray.ContextMenuStrip?.Dispose();
        tray.Dispose();
        trayIcon.Dispose();
        store.Dispose();
        lifetime.Dispose();
        Application.Current.Shutdown();
    }

    private void RefreshStatus()
    {
        Status.Text = engine.LastError ?? lastStatus;
        if (diagnostics is not null) diagnostics.Text = engine.Diagnostics();
        SideStatus.Text = engine.ManuallyPaused ? T("Обои приостановлены", "Wallpapers paused") : T("Движок запущен", "Engine running");
        tray.ContextMenuStrip?.Dispose();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add(T("Открыть", "Open"), null, (_, _) => Restore());
        menu.Items.Add(engine.ManuallyPaused ? T("Продолжить", "Resume") : T("Приостановить", "Pause"), null,
            (_, _) => engine.SetPaused(!engine.ManuallyPaused));
        menu.Items.Add(T("Следующие обои", "Next wallpaper"), null, (_, _) => Safe(Next));
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add(T("Выход", "Exit"), null, (_, _) => Exit());
        tray.ContextMenuStrip = menu;
    }

    internal void Say(string message)
    {
        if (exiting) return;
        lastStatus = message;
        Status.Text = message;
    }

    internal void Safe(Action action)
    {
        try { if (!exiting) action(); }
        catch (Exception error) { Say(error.Message); }
    }

    internal async Task SafeAsync(Func<Task> action)
    {
        try { if (!exiting) await action(); }
        catch (Exception error) { Say(error.Message); }
    }

    private void Render()
    {
        ClosePreview();
        previewContainer = null;
        metrics = null;
        diagnostics = null;
        Heading.Text = T(Sections[page].Ru, Sections[page].En);
        if (SystemParameters.ClientAreaAnimation)
            Heading.BeginAnimation(OpacityProperty, new DoubleAnimation(.55, 1, TimeSpan.FromMilliseconds(175)));
        Navigation.Children.Clear();
        for (int index = 0; index < Sections.Length; index++)
        {
            int target = index;
            var item = Sections[index];
            var button = Button(T(item.Ru, item.En), () =>
            {
                if (page == 5 && target != 5) editor?.StopPreview();
                if (page == 9 && target != 9) vsThemes?.Deactivate();
                page = target;
                Render();
            });
            button.Style = (Style)FindResource("NavButton");
            button.Background = Brush(index == page ? "#654DA1" : "#151121");
            Navigation.Children.Add(button);
        }
        HeaderActions.Children.Clear();
        HeaderActions.Children.Add(AsyncButton(T("＋ Импорт", "＋ Import"), PickFiles));
        Body.Content = page switch
        {
            0 or 1 or 2 or 3 => LibraryPage(),
            4 => Playlists(),
            5 => Editor(),
            6 => Monitors(),
            7 => Performance(),
            9 => VsThemesPage(),
            10 => DiagnosticsPage(),
            _ => Preferences()
        };
        RefreshStatus();
    }

    private FrameworkElement LibraryPage()
    {
        var panel = new StackPanel();
        if (page == 0)
        {
            var hero = Panel();
            var banner = new StackPanel();
            banner.Children.Add(Label(T("Живые обои для вашего рабочего стола", "Live wallpapers for your desktop"), 26, true));
            banner.Children.Add(Label(T("Выберите сцену, откройте предпросмотр и назначьте её на экран.",
                "Choose a scene, preview it, and assign it to a display.")));
            hero.Child = banner;
            hero.Background = new LinearGradientBrush(Color.FromRgb(73, 42, 124), Color.FromRgb(26, 52, 93), 25);
            panel.Children.Add(hero);
        }

        var tools = new WrapPanel();
        var query = new TextBox { Width = 200, ToolTip = T("Поиск по названию", "Search by name") };
        var categories = Choice(new[] { T("Все категории", "All categories") }.Concat(Store.Categories.Select(Category)));
        var kinds = Choice([T("Все форматы", "All formats"), "HTML", T("Видео", "Video"), "GIF", T("Изображения", "Images")]);
        var order = Choice([T("А → Я", "A → Z"), T("Я → А", "Z → A"), T("Сначала избранное", "Favorites first")]);
        tools.Children.Add(Label(T("Поиск", "Search")));
        tools.Children.Add(query);
        tools.Children.Add(categories);
        tools.Children.Add(kinds);
        tools.Children.Add(order);
        panel.Children.Add(tools);
        var toolbar = new WrapPanel();
        var selectedLabel = Label("", 19, true);
        var cards = new WrapPanel();
        var changeCategory = Choice(Store.Categories.Select(Category));
        var targets = DisplayChoice();
        toolbar.Children.Add(targets);
        toolbar.Children.Add(AsyncButton(T("Применить", "Apply"), async () =>
        {
            if (selected is not { } item || targets.SelectedItem is not DisplayChoiceItem target) return;
            await ApplyAndReport(item, target);
        }, true));
        toolbar.Children.Add(AsyncButton(T("Предпросмотр", "Preview"), PreviewSelected));
        if (NativeScenePreview.Available)
            toolbar.Children.Add(AsyncButton(T("Нативный предпросмотр сцены", "Native scene preview"), async () =>
            {
                if (selected is not { OriginalFile: not null } scene)
                {
                    Say(T("Выберите импортированный архив сцены.", "Select an imported scene package."));
                    return;
                }
                await NativeScenePreview.Run(scene, store.Settings.OriginalSceneAssets, limitations =>
                    MessageBox.Show(this, string.Join(Environment.NewLine, limitations) + Environment.NewLine +
                        T("Открыть доступные анимированные слои в отдельном окне?", "Open supported animated layers in a separate window?"),
                        "LiveDesk Engine · Rinka", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes, store.Settings.Language == "ru", lifetime.Token);
            }));

        if (NativeScenePreview.Available)
            toolbar.Children.Add(AsyncButton(T("Проба на рабочем столе (30 сек.)", "Desktop trial (30 sec)"), async () =>
            {
                if (selected is not { OriginalFile: not null } scene)
                {
                    Say(T("Выберите импортированный архив сцены.", "Select an imported scene package."));
                    return;
                }
                bool began = false;
                await NativeScenePreview.Run(scene, store.Settings.OriginalSceneAssets, limitations =>
                    MessageBox.Show(this, T(
                        "Экспериментальная проверка на основном мониторе. Сцена будет показана до 30 секунд. Текущие обои временно скроются на всех мониторах, а после проверки вернутся. Назначения не меняются. Запустить?",
                        "Experimental trial on the primary display. The scene runs for up to 30 seconds. Current wallpapers on all monitors are temporarily hidden and then restored. Assignments are unchanged. Start?") +
                        Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, limitations),
                        "LiveDesk Engine · Rinka", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes,
                    store.Settings.Language == "ru", lifetime.Token, engine.BeginNativeDesktopTrial,
                    () =>
                    {
                        began = true;
                        Say(T("Проба запущена. Нажми Win+D и посмотри на основной монитор.",
                            "Trial started. Press Win+D and check the primary display."));
                    });
                if (began) Say(T("Проба окончена. Восстанавливаю сохранённые обои.",
                    "The trial is over. Restoring saved wallpapers."));
            }));

        toolbar.Children.Add(Button(T("Сохранить оригинал сцены", "Save original scene"), () =>
        {
            if (selected?.OriginalFile is not { } path || !File.Exists(path))
            {
                Say(T("Для этих обоев отдельный оригинал не сохранён.", "No original package was saved for this wallpaper."));
                return;
            }
            var choice = new SaveFileDialog { FileName = Path.GetFileName(path), OverwritePrompt = true };
            if (choice.ShowDialog(this) == true) File.Copy(path, choice.FileName, true);
        }));
        toolbar.Children.Add(Button(T("В избранное / убрать", "Toggle favorite"), () =>
        {
            if (selected is null) return;
            store.SetFavorite(selected);
            selected = store.List().First(item => item.Id == selected.Id);
            Fill();
        }));
        changeCategory.ToolTip = T("Категория выбранных обоев", "Category of selected wallpaper");
        toolbar.Children.Add(changeCategory);
        toolbar.Children.Add(Button(T("Задать категорию", "Set category"), () =>
        {
            if (selected is null) return;
            store.Categorize(selected.Id, Store.Categories[changeCategory.SelectedIndex]);
            selected = store.List().First(item => item.Id == selected.Id);
            Fill();
        }));
        var previewCard = Panel();
        var previewStack = new StackPanel();
        previewStack.Children.Add(selectedLabel);
        previewStack.Children.Add(toolbar);
        previewContainer = new Border { Background = Brush("#0C0A14"), Height = 300, Margin = new Thickness(0, 4, 0, 0), CornerRadius = new CornerRadius(12) };
        previewStack.Children.Add(previewContainer);
        previewCard.Child = previewStack;
        panel.Children.Add(previewCard);
        panel.Children.Add(cards);

        void ShowSelection()
        {
            selectedLabel.Text = selected?.Name ?? T("Выберите обои", "Select a wallpaper");
            if (selected is not null) changeCategory.SelectedIndex = Math.Max(0, Array.IndexOf(Store.Categories, selected.Category));
        }

        void Fill()
        {
            cards.Children.Clear();
            var result = store.List().Where(item => page switch
            {
                1 => !item.BuiltIn, 2 => item.BuiltIn, 3 => item.Favorite, _ => true
            }).Where(item => item.Name.Contains(query.Text, StringComparison.CurrentCultureIgnoreCase) &&
                (categories.SelectedIndex == 0 || item.Category == Store.Categories[categories.SelectedIndex - 1]) &&
                (kinds.SelectedIndex == 0 || item.Kind == new[] { "", "HTML", "Video", "GIF", "Image" }[kinds.SelectedIndex]));
            result = order.SelectedIndex switch
            {
                1 => result.OrderByDescending(item => item.Name),
                2 => result.OrderByDescending(item => item.Favorite).ThenBy(item => item.Name),
                _ => result.OrderBy(item => item.Name)
            };
            var items = result.ToArray();
            if (!items.Any(item => item.Id == selected?.Id))
            {
                if (selected?.Id != items.FirstOrDefault()?.Id)
                {
                    ClosePreview();
                    if (previewContainer is not null) previewContainer.Child = null;
                }
                selected = items.FirstOrDefault();
            }
            if (items.Length == 0)
                cards.Children.Add(Label(T("В этой подборке пока нет обоев.", "No wallpapers match this view.")));
            foreach (var item in items)
            {
                var card = Button("", () =>
                {
                    selected = item;
                    ShowSelection();
                    if (item.PartialScene) Say(item.CompatibilityNotice);
                    _ = SafeAsync(PreviewSelected);
                });
                card.Width = 208;
                card.Padding = new Thickness(9);
                card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                var content = new StackPanel();
                var thumbnail = Thumbnail(item);
                if (thumbnail is not null) content.Children.Add(thumbnail);
                var title = Label((item.Favorite ? "★ " : "") + item.Name, 16, true);
                title.Margin = new Thickness(0, 7, 0, 4);
                content.Children.Add(title);
                content.Children.Add(Label(Category(item.Category) + " · " + T(item.Kind == "Video" ? "Видео" : item.Kind == "Image" ? "Изображение" : item.Kind, item.Kind), 12));
                card.Content = content;
                cards.Children.Add(card);
            }
            ShowSelection();
        }

        query.TextChanged += (_, _) => Fill();
        categories.SelectionChanged += (_, _) => Fill();
        kinds.SelectionChanged += (_, _) => Fill();
        order.SelectionChanged += (_, _) => Fill();
        Fill();
        return panel;
    }

    private static FrameworkElement? Thumbnail(Wallpaper item)
    {
        string path = item.BuiltIn ? Path.Combine(Path.GetDirectoryName(item.File)!, "poster.jpg")
            : item.PreviewFile ?? (item.Kind is "Image" or "GIF" ? item.File : "");
        if (!File.Exists(path)) return null;
        try
        {
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.DecodePixelWidth = 400;
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return new Border
            {
                CornerRadius = new CornerRadius(7), Height = 104,
                Background = new ImageBrush(image) { Stretch = Stretch.UniformToFill }
            };
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or FormatException) { return null; }
    }

    private async Task PreviewSelected()
    {
        if (selected is null || previewContainer is null) return;
        ClosePreview();
        var surface = new Surface();
        preview = surface;
        engine.SetAudioPreview(true);
        previewContainer.Child = surface.View;
        Wallpaper item = selected;
        try
        {
            var environment = await engine.EnvironmentTask();
            if (preview == surface)
            {
                await surface.Open(environment, item);
                if (preview == surface) previewTimer.Start();
            }
        }
        catch
        {
            if (preview != surface) return;
            ClosePreview();
            if (previewContainer is not null) previewContainer.Child = null;
            throw;
        }
    }

    private void ClosePreview()
    {
        previewTimer.Stop();
        if (preview is null) return;
        if (previewContainer is not null) previewContainer.Child = null;
        preview.Dispose();
        preview = null;
        engine.SetAudioPreview(false);
    }

    private async Task PickFiles()
    {
        var dialog = new OpenFileDialog
        {
            Multiselect = true, Filter = "Файлы обоев|*.mp4;*.webm;*.mov;*.avi;*.gif;*.png;*.jpg;*.jpeg;*.html;*.htm;*.zip;*.rar;*.7z;*.pkg;*.json"
        };
        if (dialog.ShowDialog(this) == true) await Import(dialog.FileNames);
    }

    private async Task Import(string[] files)
    {
        if (importing) return;
        importing = true;
        var errors = new List<string>();
        var partial = new List<string>();
        int count = 0;
        try
        {
            foreach (string file in files)
            {
                try
                {
                    selected = await importer.Import(file);
                    if (selected.PartialScene) partial.Add(selected.Name + " — " + selected.CompatibilityNotice);
                    count++;
                }
                catch (Exception error) { errors.Add(Path.GetFileName(file) + " · " + error.Message); }
            }
            if (exiting) return;
            if (count > 0)
            {
                if (page == 5) editor?.StopPreview();
                page = 1;
                Render();
            }
            string warning = partial.Count == 0 ? "" : " · " + string.Join(" · ", partial);
            Say($"{T("Импортировано", "Imported")} {count}" + warning +
                (errors.Count > 0 ? " · " + string.Join(" · ", errors) : ""));
        }
        finally { importing = false; }
    }

    private async Task Download(string url)
    {
        if (importing) return;
        importing = true;
        try
        {
            Say(T("Загрузка файла…", "Downloading file…"));
            selected = await importer.Download(url);
            if (exiting) return;
            page = 1;
            Render();
            Say(selected?.PartialScene == true ? selected.CompatibilityNotice : T("Файл импортирован", "File imported"));
        }
        finally { importing = false; }
    }

    private int applyRequest;
    private async Task ApplyAndReport(Wallpaper item, DisplayChoiceItem target)
    {
        engine.Apply(target.Key, item);
        int request = ++applyRequest;
        nextTarget = target.Key;
        Say(T("Проверяю запуск обоев", "Checking wallpaper startup") + " · " + target);
        try
        {
            await engine.WaitUntilReady(target.Key, item, lifetime.Token, TimeSpan.FromSeconds(60));
            if (request == applyRequest)
                Say(T("Движок готов. Проверь, видны ли обои на рабочем столе.", "The renderer is ready. Check whether the wallpaper is visible on the desktop."));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            string message = error is TimeoutException
                ? T("Не удалось подтвердить запуск за 60 секунд. Последний этап: ", "Startup was not confirmed within 60 seconds. Last stage: ") + engine.StartupStage
                : T("Не удалось запустить обои: ", "Wallpaper could not start: ") + error.Message;
            engine.LogDiagnostic(message);
            if (request == applyRequest) Say(message);
        }
    }

    private FrameworkElement VsThemesPage()
    {
        if (vsThemes is not null) return vsThemes;
        var displays = DisplayChoice();
        vsThemes = new VsThemesView(this, store, importer, displays, item =>
        {
            if (displays.SelectedItem is not DisplayChoiceItem target) return;
            _ = SafeAsync(() => ApplyAndReport(item, target));
        });
        return vsThemes;
    }

    internal async Task ShowVsThemesPreview(Wallpaper item, Border target)
    {
        if (page != 9 || !IsVisible || exiting) return;
        ClosePreview();
        previewContainer = target;
        selected = item;
        await PreviewSelected();
    }

    internal void CloseVsThemesPreview()
    {
        if (page == 9) ClosePreview();
    }

    private void Next()
    {
        var items = store.List().Where(item => item.CanApply).OrderBy(item => item.Name).ToArray();
        if (items.Length == 0) return;
        string? target = nextTarget ?? store.Settings.Assignments.Keys.FirstOrDefault() ?? Forms.Screen.PrimaryScreen?.DeviceName;
        if (target is null) return;
        store.Settings.Assignments.TryGetValue(target, out var current);
        int index = Array.FindIndex(items, item => item.Id == current);
        var item = items[(index + 1) % items.Length];
        engine.Apply(target, item);
        Say(item.Name);
    }

    private sealed record DisplayChoiceItem(string Key, string Caption)
    {
        public override string ToString() => Caption;
    }

    private string DisplayName(Forms.Screen screen) =>
        $"{screen.DeviceName.Replace(@"\\.\", "")} · {screen.Bounds.Width} × {screen.Bounds.Height}" +
        (screen.Primary ? " · " + T("основной", "primary") : "");

    private ComboBox DisplayChoice() => Choice(Forms.Screen.AllScreens.Select(screen => new DisplayChoiceItem(screen.DeviceName, DisplayName(screen)))
        .Append(new DisplayChoiceItem(Store.Span, T("На все экраны", "Span all displays"))));

    private FrameworkElement Monitors()
    {
        var panel = new StackPanel();
        panel.Children.Add(Button(T("Обновить список экранов", "Refresh displays"), Render));
        var items = store.List().Where(item => item.CanApply).OrderBy(item => item.Name).ToArray();
        foreach (DisplayChoiceItem target in DisplayChoice().Items)
        {
            var box = Panel();
            var layout = new StackPanel();
            layout.Children.Add(Label(target.Caption, 19, true));
            var options = new WrapPanel();
            var wallpapers = Choice(items);
            if (store.Settings.Assignments.TryGetValue(target.Key, out var id))
                wallpapers.SelectedItem = items.FirstOrDefault(item => item.Id == id);
            else wallpapers.SelectedIndex = -1;
            options.Children.Add(wallpapers);
            options.Children.Add(Button(T("Применить", "Apply"), () =>
            {
                if (wallpapers.SelectedItem is not Wallpaper item) return;
                engine.Apply(target.Key, item);
                nextTarget = target.Key;
                Render();
            }, true));
            options.Children.Add(Button(T("Снять обои", "Clear wallpaper"), () =>
            {
                engine.Clear(target.Key);
                Render();
            }));
            layout.Children.Add(options);
            box.Child = layout;
            panel.Children.Add(box);
        }
        panel.Children.Add(Button(T("Восстановить обычный рабочий стол", "Restore Windows desktop"), () =>
        {
            engine.SetPaused(true);
            engine.Clear();
            Render();
        }));
        return panel;
    }

    private FrameworkElement Playlists()
    {
        var layout = new StackPanel();
        var schedules = new ListBox { Height = 110, ItemsSource = store.Settings.Schedules.Select(
            entry => $"{entry.Name} · {entry.Start} · {entry.Minutes} min").ToArray() };
        layout.Children.Add(schedules);
        var name = new TextBox { Width = 220 };
        var start = new TextBox { Width = 80, Text = "09:00" };
        var minutes = new TextBox { Width = 70, Text = "15" };
        var outputs = DisplayChoice();
        var options = new WrapPanel();
        options.Children.Add(Field(T("Название", "Name"), name));
        options.Children.Add(Field(T("Запуск · ЧЧ:ММ", "Start · HH:mm"), start));
        options.Children.Add(Field(T("Интервал · мин", "Interval · min"), minutes));
        options.Children.Add(Field(T("Экран", "Display"), outputs));
        layout.Children.Add(options);
        layout.Children.Add(Label(T("Выберите несколько обоев. Перетасуйте порядок кнопками под списком.",
            "Select several wallpapers. Use the buttons below to reorder them.")));
        var items = new System.Collections.ObjectModel.ObservableCollection<Wallpaper>(store.List().OrderBy(item => item.Name));
        var wallpapers = new ListBox { ItemsSource = items, SelectionMode = SelectionMode.Multiple, Height = 220 };
        layout.Children.Add(wallpapers);
        var actions = new WrapPanel();
        void Move(int delta)
        {
            if (wallpapers.SelectedItem is not Wallpaper item) return;
            int from = items.IndexOf(item);
            int to = from + delta;
            if (to < 0 || to >= items.Count) return;
            items.Move(from, to);
            wallpapers.ScrollIntoView(item);
        }
        actions.Children.Add(Button("↑", () => Move(-1)));
        actions.Children.Add(Button("↓", () => Move(1)));
        actions.Children.Add(Button(T("Сохранить плейлист", "Save playlist"), () =>
        {
            if (string.IsNullOrWhiteSpace(name.Text) || outputs.SelectedItem is not DisplayChoiceItem target ||
                !TimeOnly.TryParseExact(start.Text, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
                !int.TryParse(minutes.Text, out int interval) || interval is < 1 or > 1440 || wallpapers.SelectedItems.Count == 0)
                throw new InvalidOperationException(T("Укажите имя, время ЧЧ:ММ, интервал 1–1440 и обои.",
                    "Enter a name, HH:mm start time, an interval of 1–1440, and select wallpapers."));
            var entry = new Schedule(name.Text.Trim(), start.Text, interval, target.Key,
                items.Where(item => wallpapers.SelectedItems.Contains(item)).Select(item => item.Id).ToArray());
            int index = schedules.SelectedIndex;
            if (index >= 0) store.Settings.Schedules[index] = entry;
            else store.Settings.Schedules.Add(entry);
            store.Save();
            Render();
        }, true));
        actions.Children.Add(Button(T("Новый", "New"), () => { schedules.SelectedIndex = -1; name.Clear(); wallpapers.UnselectAll(); }));
        actions.Children.Add(Button(T("Удалить выбранный", "Delete selected"), () =>
        {
            if (schedules.SelectedIndex < 0) return;
            store.Settings.Schedules.RemoveAt(schedules.SelectedIndex);
            store.Save();
            Render();
        }));
        layout.Children.Add(actions);
        schedules.SelectionChanged += (_, _) =>
        {
            if (schedules.SelectedIndex < 0) return;
            var entry = store.Settings.Schedules[schedules.SelectedIndex];
            name.Text = entry.Name;
            start.Text = entry.Start;
            minutes.Text = entry.Minutes.ToString(CultureInfo.InvariantCulture);
            outputs.SelectedItem = outputs.Items.Cast<DisplayChoiceItem>().FirstOrDefault(item => item.Key == entry.Target);
            for (int index = 0; index < entry.Items.Length; index++)
            {
                var item = items.FirstOrDefault(value => value.Id == entry.Items[index]);
                if (item is not null) items.Move(items.IndexOf(item), index);
            }
            wallpapers.UnselectAll();
            foreach (var item in items.Where(item => entry.Items.Contains(item.Id))) wallpapers.SelectedItems.Add(item);
        };
        return layout;
    }

    private FrameworkElement Editor() => editor ??= new EditorView(this, store, importer, engine);

    private FrameworkElement Performance()
    {
        var settings = store.Settings;
        var panel = new StackPanel();
        var metricBox = Panel();
        metrics = Label("", 22, true);
        metricBox.Child = metrics;
        panel.Children.Add(metricBox);
        UpdateMetrics();
        var game = Button(engine.ManuallyPaused ? T("Продолжить", "Resume") : T("Включить игровой режим", "Pause for gaming"), () =>
        {
            engine.SetPaused(!engine.ManuallyPaused);
            Render();
        }, true);
        panel.Children.Add(game);
        panel.Children.Add(Check(T("Пауза при полноэкранном окне", "Pause for fullscreen windows"), settings.PauseFullscreen, value => settings.PauseFullscreen = value));
        panel.Children.Add(Check(T("Пауза при перекрытии рабочей области активным окном", "Pause when the active window covers a display work area"),
            settings.PauseCovered, value => settings.PauseCovered = value));
        panel.Children.Add(Check(T("Пауза при работе от батареи", "Pause on battery"), settings.PauseBattery, value => settings.PauseBattery = value));
        var fpsValues = new[] { 15, 30, 60, 120, 0 };
        var fps = Choice(new[] { "15 FPS", "30 FPS", "60 FPS", "120 FPS", T("Без ограничения", "Unlimited") });
        fps.SelectedIndex = Math.Max(0, Array.IndexOf(fpsValues, settings.Fps));
        fps.SelectionChanged += (_, _) => { settings.Fps = fpsValues[fps.SelectedIndex]; store.Save(); };
        panel.Children.Add(Field(T("Частота кадров сцен LiveDesk", "LiveDesk scene frame rate"), fps));
        var qualities = new[] { .5, .75, 1.0 };
        var quality = Choice(new[] { T("Низкое", "Low"), T("Среднее", "Medium"), T("Высокое", "High") });
        quality.SelectedIndex = Math.Max(0, Array.IndexOf(qualities, settings.Quality));
        quality.SelectionChanged += (_, _) => { settings.Quality = qualities[quality.SelectedIndex]; store.Save(); };
        panel.Children.Add(Field(T("Качество Canvas и WebGL", "Canvas and WebGL quality"), quality));
        var rules = new TextBox { Text = settings.PausedApps, Width = 310, MaxLength = 2000 };
        var memory = new TextBox { Text = settings.MemoryLimitMb.ToString(CultureInfo.InvariantCulture), Width = 100 };
        panel.Children.Add(Field(T("Пауза в приложениях · имена процессов через запятую", "Pause for apps · comma-separated process names"), rules));
        panel.Children.Add(Field(T("Лимит памяти, МБ · 0 = выкл.", "Memory cap, MB · 0 = off"), memory));
        panel.Children.Add(Button(T("Сохранить правила", "Save rules"), () =>
        {
            if (!int.TryParse(memory.Text, out int maximum) || maximum is < 0 or > 1048576)
                throw new InvalidOperationException(T("Укажите лимит от 0 до 1048576 МБ.", "Enter a cap from 0 to 1048576 MB."));
            settings.MemoryLimitMb = maximum;
            settings.PausedApps = rules.Text;
            store.Save();
            Say(T("Правила сохранены", "Rules saved"));
        }));
        return panel;
    }

    private FrameworkElement Preferences()
    {
        var settings = store.Settings;
        var panel = new StackPanel();
        var language = Choice(new[] { "Русский", "English" });
        language.SelectedIndex = settings.Language == "ru" ? 0 : 1;
        language.SelectionChanged += (_, _) =>
        {
            settings.Language = language.SelectedIndex == 0 ? "ru" : "en";
            store.Save();
            editor?.Dispose();
            editor = null;
            Render();
        };
        panel.Children.Add(Field(T("Язык", "Language"), language));
        const string runPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string runName = "LiveDeskEngine";
        using var current = Registry.CurrentUser.OpenSubKey(runPath);
        panel.Children.Add(Check(T("Запускать вместе с Windows", "Start with Windows"), current?.GetValue(runName) is not null, value =>
        {
            using var key = Registry.CurrentUser.CreateSubKey(runPath);
            if (value) key.SetValue(runName, "\""+ Environment.ProcessPath + "\" --background");
            else key.DeleteValue(runName, false);
        }));
        panel.Children.Add(Check(T("Анализировать системный звук для сцен", "Analyze system audio for scenes"), settings.AudioReactive, value => settings.AudioReactive = value));
        panel.Children.Add(Slider(T("Яркость", "Brightness"), 0.35, 1.8, settings.Brightness, value => settings.Brightness = value));
        panel.Children.Add(Slider(T("Контрастность", "Contrast"), 0.4, 2, settings.Contrast, value => settings.Contrast = value));
        panel.Children.Add(Slider(T("Насыщенность", "Saturation"), 0, 2.5, settings.Saturation, value => settings.Saturation = value));
        panel.Children.Add(Slider(T("Скорость", "Speed"), .25, 3, settings.Speed, value => settings.Speed = value));
        panel.Children.Add(Slider(T("Громкость", "Volume"), 0, 1, settings.Volume, value => settings.Volume = value));
        string NoOriginalAssets() => T("Папка оригинальных ресурсов не задана", "No original assets folder configured");
        var originalAssets = Label(string.IsNullOrEmpty(settings.OriginalSceneAssets) ?
            NoOriginalAssets() : settings.OriginalSceneAssets);
        panel.Children.Add(originalAssets);
        var sceneButtons = new WrapPanel();
        sceneButtons.Children.Add(Button(T("Выбрать свои ресурсы Wallpaper Engine", "Choose your own Wallpaper Engine assets"), () =>
        {
            var dialog = new OpenFolderDialog
            {
                Title = T("Папка Wallpaper Engine или её подпапка assets", "Wallpaper Engine folder or its assets subfolder")
            };
            if (dialog.ShowDialog(this) != true) return;
            settings.OriginalSceneAssets = OriginalSceneAssetsDirectory.Resolve(dialog.FolderName);
            store.Save();
            originalAssets.Text = settings.OriginalSceneAssets;
        }));
        sceneButtons.Children.Add(Button(T("Сбросить папку ресурсов", "Clear original assets folder"), () =>
        {
            settings.OriginalSceneAssets = "";
            store.Save();
            originalAssets.Text = NoOriginalAssets();
        }));
        sceneButtons.Children.Add(Button(T("Открыть журнал рендеринга", "Open rendering log"), () =>
        {
            string path = engine.SceneLogPath;
            if (!File.Exists(path)) { Say(T("Ошибок в журнале пока нет.", "The log is empty.")); return; }
            var process = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true };
            System.Diagnostics.Process.Start(process)?.Dispose();
        }));
        panel.Children.Add(sceneButtons);
        var manifest = new TextBox { MinWidth = 350, Text = settings.UpdateManifest };
        var trustStatus = Label(settings.UpdatePublicKey.Length == 0 ? T("Ключ обновлений не выбран", "No update key selected") :
            T("Открытый ключ обновлений выбран", "Update key selected"));
        panel.Children.Add(Field(T("Манифест обновлений HTTPS", "HTTPS update manifest"), manifest));
        panel.Children.Add(trustStatus);
        var updateButtons = new WrapPanel();
        updateButtons.Children.Add(Button(T("Сохранить адрес", "Save address"), () =>
        {
            string value = manifest.Text.Trim();
            if (value.Length > 0 && !UpdateCatalog.IsHttps(value, out _))
                throw new InvalidDataException(T("Для адреса обновлений требуется HTTPS.", "The update URL requires HTTPS."));
            settings.UpdateManifest = value;
            store.Save();
        }));
        updateButtons.Children.Add(Button(T("Выбрать доверенный ключ PEM", "Choose trusted PEM key"), () =>
        {
            var key = new OpenFileDialog { Filter = "Открытый ключ ECDSA|*.pem" };
            if (key.ShowDialog(this) != true) return;
            if (new FileInfo(key.FileName).Length > 4096) throw new InvalidDataException("Файл ключа слишком велик.");
            string publicKey = File.ReadAllText(key.FileName);
            UpdateCatalog.ValidateKey(publicKey);
            settings.UpdatePublicKey = publicKey;
            store.Save();
            trustStatus.Text = T("Открытый ключ обновлений выбран", "Update key selected");
        }));
        updateButtons.Children.Add(AsyncButton(T("Проверить обновления", "Check for updates"), () => CheckUpdate(manual: true)));
        panel.Children.Add(updateButtons);
        panel.Children.Add(Check(T("Автоматически устанавливать подписанные обновления", "Automatically install signed updates"),
            settings.AutoUpdate, value =>
            {
                if (value && (!UpdateCatalog.IsHttps(settings.UpdateManifest, out _) || settings.UpdatePublicKey.Length == 0))
                    throw new InvalidDataException("Сначала укажите адрес и открытый ключ обновлений.");
                settings.AutoUpdate = value;
                if (value) updateTimer.Interval = TimeSpan.FromSeconds(15);
            }));
        var url = new TextBox { MinWidth = 360 };
        panel.Children.Add(Field(T("Прямая HTTPS-ссылка на файл", "Direct HTTPS file URL"), url));
        panel.Children.Add(AsyncButton(T("Скачать в библиотеку", "Download to library"), () => Download(url.Text.Trim())));
        panel.Children.Add(Label(T("Ctrl+Alt+P · пауза   Ctrl+Alt+N · следующие обои",
            "Ctrl+Alt+P · pause   Ctrl+Alt+N · next wallpaper")));
        return panel;
    }

    private FrameworkElement DiagnosticsPage()
    {
        var panel = new StackPanel();
        var controls = new WrapPanel();
        controls.Children.Add(Button(T("Обновить состояние", "Refresh"), () =>
        {
            diagnostics!.Text = engine.Diagnostics();
            var value = usage.Sample(engine.ProcessIds());
            if (value.Gpu is double gpu) diagnostics.Text += $"{Environment.NewLine}GPU: {gpu:F1}% по счётчикам Windows.";
        }));
        controls.Children.Add(Button(T("Перезапустить движок", "Restart engine"), () =>
        {
            engine.Restart();
            Say(T("Повторная инициализация запрошена.", "Reinitialization requested."));
        }));
        controls.Children.Add(AsyncButton(T("Экспортировать журнал", "Export log"), ExportDiagnostics));
        controls.Children.Add(Button(T("Проверить PNG, MP4, HTML и GIF", "Test PNG, MP4, HTML and GIF"), RequestDesktopTest, true));
        panel.Children.Add(controls);
        diagnostics = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MinHeight = 250, MaxHeight = 550,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = engine.Diagnostics()
        };
        panel.Children.Add(diagnostics);
        return panel;
    }

    private async Task ExportDiagnostics()
    {
        var save = new SaveFileDialog { FileName = "LiveDesk-диагностика.txt", Filter = "Журнал|*.txt" };
        if (save.ShowDialog(this) != true) return;
        var report = new System.Text.StringBuilder().AppendLine(engine.Diagnostics());
        string test = Path.Combine(store.Root, "Logs", "desktop-test.txt");
        foreach (string file in new[] { engine.SceneLogPath + ".old", engine.SceneLogPath, test })
        {
            if (File.Exists(file)) report.AppendLine().AppendLine(Path.GetFileName(file)).AppendLine(await File.ReadAllTextAsync(file));
        }
        await File.WriteAllTextAsync(save.FileName, report.ToString());
        Say(T("Журнал сохранён.", "Log exported."));
    }

    internal void RequestDesktopTest()
    {
        if (desktopTesting || exiting) return;
        Restore();
        if (MessageBox.Show(this, "Сверните остальные окна на основном мониторе. Тест по очереди покажет четыре цветных фона. " +
            "Настройки сохранятся. Проверка читает только несколько пикселей экрана. Начать?",
            "Диагностика рабочего стола", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
        _ = SafeAsync(async () =>
        {
            desktopTesting = true;
            ClosePreview();
            Hide();
            try
            {
                string report = await DesktopAcceptance.Run(store, engine, lifetime.Token);
                Say("Отчёт тестирования сохранён · " + report);
            }
            finally
            {
                desktopTesting = false;
                if (!exiting) { page = 10; Restore(); Render(); }
            }
        });
    }

    private async Task CheckUpdate(bool manual)
    {
        if (checkingUpdate || exiting) return;
        checkingUpdate = true;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        request.CancelAfter(TimeSpan.FromMinutes(8));
        try
        {
            ReleaseUpdate? release = await Updater.Check(store.Settings, request.Token);
            if (release is null)
            {
                if (manual) Say(T("Обновления не найдены.", "No update available."));
                return;
            }
            if (manual && MessageBox.Show(this, T($"Установить версию {release.Version}?",
                $"Install version {release.Version}?"), "LiveDesk Engine", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
            Say(T("Скачиваю и проверяю обновление…", "Downloading and verifying the update…"));
            string installer = await Updater.Stage(store, release, request.Token);
            if (exiting)
            {
                File.Delete(installer);
                return;
            }
            Updater.Apply(installer, release);
            Exit();
        }
        finally { checkingUpdate = false; }
    }

    private void UpdatePreview()
    {
        if (preview is not null)
        {
            var point = Mouse.GetPosition(preview.View);
            _ = preview.Update(store.Settings, false,
                Math.Clamp(point.X / Math.Max(1, preview.View.ActualWidth), 0, 1),
                Math.Clamp(point.Y / Math.Max(1, preview.View.ActualHeight), 0, 1), engine.AudioLevel);
        }
    }

    private void UpdateMetrics()
    {
        if (!IsVisible || metrics is null) return;
        var sample = usage.Sample(engine.ProcessIds());
        string gpu = sample.Gpu is double value ? $"{value:F1}%" : "—";
        metrics.Text = $"CPU {sample.Cpu:F1}%     GPU {gpu}     RAM {sample.Memory / 1048576.0:F0} MB";
    }

    private CheckBox Check(string label, bool current, Action<bool> changed)
    {
        var box = new CheckBox { Content = label, IsChecked = current };
        box.Click += (_, _) => Safe(() => { changed(box.IsChecked == true); store.Save(); });
        return box;
    }

    private FrameworkElement Slider(string label, double min, double max, double current, Action<double> changed)
    {
        var text = Label($"{label} · {current:F2}");
        var slider = new Slider { Minimum = min, Maximum = max, Value = current, Width = 290,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 8) };
        slider.ValueChanged += (_, _) => Safe(() =>
        {
            changed(slider.Value);
            text.Text = $"{label} · {slider.Value:F2}";
            store.Save();
        });
        var panel = new StackPanel();
        panel.Children.Add(text);
        panel.Children.Add(slider);
        return panel;
    }

    internal Button Button(string title, Action action, bool accent = false)
    {
        var button = new Button { Content = title };
        if (accent) button.Background = Brush("#6546B5");
        button.Click += (_, _) => Safe(action);
        return button;
    }

    internal Button AsyncButton(string title, Func<Task> action, bool accent = false)
    {
        var button = new Button { Content = title };
        if (accent) button.Background = Brush("#6546B5");
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            await SafeAsync(action);
            button.IsEnabled = true;
        };
        return button;
    }

    internal static ComboBox Choice<T>(IEnumerable<T> options) =>
        new() { ItemsSource = options.ToArray(), SelectedIndex = 0, MinWidth = 108 };

    internal static StackPanel Field(string title, UIElement control)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 6, 7) };
        panel.Children.Add(Label(title, 12));
        panel.Children.Add(control);
        return panel;
    }

    internal static TextBlock Label(string title, double size = 14, bool bold = false) =>
        new() { Text = title, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            Margin = new Thickness(0, 0, 8, 7), VerticalAlignment = VerticalAlignment.Center };

    internal static Border Panel() => new()
    {
        Padding = new Thickness(15), Margin = new Thickness(0, 0, 0, 13), CornerRadius = new CornerRadius(14),
        Background = Brush("#B8221D34"), BorderBrush = Brush("#3E3454"), BorderThickness = new Thickness(1)
    };

    internal static SolidColorBrush Brush(string value) => new((Color)ColorConverter.ConvertFromString(value));
}
