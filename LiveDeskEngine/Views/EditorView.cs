using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LiveDeskEngine.Engine;
using LiveDeskEngine.Library;
using Microsoft.Win32;
using static LiveDeskEngine.MainWindow;

namespace LiveDeskEngine.Views;

public sealed class SceneLayer
{
    public string Kind { get; set; } = "Text";
    public string Text { get; set; } = "";
    public string Asset { get; set; } = "";
    public string Color { get; set; } = "#ab8cff";
    public string TargetDate { get; set; } = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
    public double Scale { get; set; } = 1;
    public double Opacity { get; set; } = 1;
    public double Motion { get; set; } = 0.3;
    public double Parallax { get; set; }
    public double Audio { get; set; }
    public double Glow { get; set; }
}

public sealed class SceneProject
{
    public string Version { get; set; } = "1";
    public string Name { get; set; } = "Untitled";
    public string Background { get; set; } = "#0e1024";
    public List<SceneLayer> Layers { get; set; } = [];
}

internal sealed class EditorView : StackPanel, IDisposable
{
    private const long AssetLimit = 512L * 1024 * 1024;
    private const string LayerDragFormat = "LiveDeskEngine.Editor.SceneLayer";
    private static readonly string[] Types = ["Text", "Clock", "Date", "Calendar", "Countdown", "Image", "Video", "Particles", "Snow", "Rain", "Fog", "Water", "Aurora", "Stars", "Fireflies", "Galaxy", "Bubbles", "Embers", "Smoke", "Clouds", "Lightning", "Comets", "MeteorShower", "Plasma", "Lava", "Matrix", "DigitalRain", "Circuit", "HexGrid", "Waveform", "Equalizer", "Rings", "Ripples", "Vortex", "Tunnel", "Fractal", "Mandala", "NeonGrid", "CityLights", "Ocean", "Underwater", "Leaves", "Petals", "Sakura", "Dandelions", "Dust", "Confetti", "Bokeh", "Geometric", "Orbs", "Energy", "Spectrum", "GLSL"];
    private readonly MainWindow owner;
    private readonly Importer importer;
    private readonly WallpaperEngine engine;
    private readonly Store store;
    private readonly string workspace;
    private string projectFolder;
    private readonly ListBox layers;
    private readonly TextBox title;
    private readonly TextBox background;
    private readonly Border previewBox;
    private readonly StackPanel properties;
    private readonly ObservableCollection<SceneLayer> model = [];
    private readonly SceneHistory<LayerListState> layerHistory = new(state => state with { Layers = state.Layers.ToArray() });
    private readonly Button undoLayers;
    private readonly Button redoLayers;
    private readonly DispatcherTimer timer;
    private Surface? surface;
    private bool modified = true;
    private string? lastProject;
    private readonly ExclusiveOperation session;
    private long previewGeneration;
    private SceneLayer? dragLayer;
    private Point dragStart;
    private string? dragToken;
    private sealed record LayerListState(SceneLayer[] Layers, int SelectedIndex);

    public EditorView(MainWindow owner, Store store, Importer importer, WallpaperEngine engine)
    {
        session = new ExclusiveOperation(RemoveWorkspace);
        this.owner = owner;
        this.importer = importer;
        this.engine = engine;
        this.store = store;
        workspace = Path.Combine(store.Root, "Editor", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        projectFolder = NewFolder();

        title = new TextBox { Text = T("Новая сцена", "New scene"), MinWidth = 190, MaxLength = 100 };
        background = new TextBox { Text = "#0e1024", Width = 90, MaxLength = 7 };
        title.TextChanged += (_, _) => modified = true;
        background.TextChanged += (_, _) => modified = true;
        var header = new WrapPanel();
        header.Children.Add(Field(T("Название проекта", "Project name"), title));
        header.Children.Add(Field(T("Цвет фона · #RRGGBB", "Background · #RRGGBB"), background));
        header.Children.Add(owner.AsyncButton(T("Открыть ZIP проекта", "Open project ZIP"), () => RunCommand(OpenProject)));
        header.Children.Add(owner.AsyncButton(T("Предпросмотр", "Preview"), () => RunCommand(StartPreview), true));
        header.Children.Add(owner.AsyncButton(T("Сохранить в библиотеку", "Save to library"), () => RunCommand(Save), true));
        header.Children.Add(owner.AsyncButton(T("Экспорт ZIP", "Export ZIP"), () => RunCommand(Export)));
        Children.Add(header);
        previewBox = Panel();
        previewBox.Height = 260;
        Children.Add(previewBox);

        var commands = new WrapPanel();
        var kind = Choice(Types.Select(TypeLabel));
        commands.Children.Add(kind);
        commands.Children.Add(owner.AsyncButton(T("Добавить слой", "Add layer"), () => RunCommand(token => Add(Types[kind.SelectedIndex], token))));
        undoLayers = owner.Button(T("Отменить изменение списка", "Undo layer list change"), () =>
        {
            if (layerHistory.CanUndo) RestoreLayerList(layerHistory.Undo(CaptureLayerList()));
        });
        redoLayers = owner.Button(T("Повторить изменение списка", "Redo layer list change"), () =>
        {
            if (layerHistory.CanRedo) RestoreLayerList(layerHistory.Redo(CaptureLayerList()));
        });
        RefreshLayerHistoryButtons();
        commands.Children.Add(undoLayers);
        commands.Children.Add(redoLayers);
        commands.Children.Add(owner.Button("↑", () => Move(-1)));
        commands.Children.Add(owner.Button("↓", () => Move(1)));
        commands.Children.Add(owner.Button(T("Дублировать слой", "Duplicate layer"), Duplicate));
        commands.Children.Add(owner.Button(T("Удалить слой", "Remove layer"), () =>
        {
            if (layers?.SelectedIndex is >= 0 and int index)
            {
                RecordLayerList();
                model.RemoveAt(index);
                if (model.Count > 0) layers.SelectedIndex = Math.Min(index, model.Count - 1);
                modified = true;
            }
        }));
        Children.Add(commands);
        layers = new ListBox { Height = 112, ItemsSource = model, DisplayMemberPath = "Kind", AllowDrop = true };
        layers.PreviewMouseLeftButtonDown += BeginLayerDrag;
        layers.PreviewMouseLeftButtonUp += (_, _) => { if (dragToken is null) dragLayer = null; };
        layers.PreviewMouseMove += StartLayerDrag;
        layers.DragOver += (_, e) =>
        {
            e.Effects = LayerDropIndices(e) is { } move && move.From != move.To
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        layers.Drop += (_, e) =>
        {
            e.Effects = LayerDropIndices(e) is { } move && MoveLayer(move.From, move.To)
                ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        Children.Add(layers);
        properties = new StackPanel();
        Children.Add(properties);
        layers.SelectionChanged += (_, _) => ShowLayer();
        model.Add(new SceneLayer { Kind = "Particles", Motion = .4, Parallax = .4 });
        model.Add(new SceneLayer { Kind = "Clock", Color = "#f4edff", Motion = 0, Glow = .45 });
        layers.SelectedIndex = 1;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        timer.Tick += (_, _) => RefreshPreview();
    }

    private string T(string ru, string en) => owner.T(ru, en);

    private string TypeLabel(string type) => type switch
    {
        "Text" => T("Текст", "Text"), "Clock" => T("Часы и дата", "Clock and date"),
        "Date" => T("Дата", "Date"), "Calendar" => T("Календарь", "Calendar"),
        "Countdown" => T("Обратный отсчёт", "Countdown"),
        "Image" => T("Изображение", "Image"), "Video" => T("Видео", "Video"),
        "Particles" => T("Частицы", "Particles"), "Snow" => T("Снег", "Snow"),
        "Rain" => T("Дождь", "Rain"), "Fog" => T("Туман", "Fog"),
        "Water" => T("Вода", "Water"), "Aurora" => T("Северное сияние", "Aurora"),
        "Stars" => T("Звёздное небо", "Starfield"), "Fireflies" => T("Светлячки", "Fireflies"),
        "Galaxy" => T("Галактика", "Galaxy"),
        "Bubbles" => T("Пузыри", "Bubbles"),
        "Embers" => T("Искры", "Embers"),
        "Smoke" => T("Дым", "Smoke"),
        "Clouds" => T("Облака", "Clouds"),
        "Lightning" => T("Молнии", "Lightning"),
        "Comets" => T("Кометы", "Comets"),
        "MeteorShower" => T("Метеорный поток", "Meteor shower"),
        "Plasma" => T("Плазма", "Plasma"),
        "Lava" => T("Лава", "Lava"),
        "Matrix" => T("Матрица", "Matrix rain"),
        "DigitalRain" => T("Цифровой дождь", "Digital rain"),
        "Circuit" => T("Электросхема", "Circuit board"),
        "HexGrid" => T("Шестиугольная сетка", "Hex grid"),
        "Waveform" => T("Звуковая волна", "Waveform"),
        "Equalizer" => T("Эквалайзер", "Equalizer"),
        "Rings" => T("Кольца", "Rings"),
        "Ripples" => T("Круги на воде", "Ripples"),
        "Vortex" => T("Вихрь", "Vortex"),
        "Tunnel" => T("Тоннель", "Tunnel"),
        "Fractal" => T("Фрактал", "Fractal"),
        "Mandala" => T("Мандала", "Mandala"),
        "NeonGrid" => T("Неоновая сетка", "Neon grid"),
        "CityLights" => T("Огни города", "City lights"),
        "Ocean" => T("Океан", "Ocean"),
        "Underwater" => T("Подводный мир", "Underwater"),
        "Leaves" => T("Листья", "Leaves"),
        "Petals" => T("Лепестки", "Petals"),
        "Sakura" => T("Сакура", "Sakura"),
        "Dandelions" => T("Одуванчики", "Dandelions"),
        "Dust" => T("Пыль", "Dust"),
        "Confetti" => T("Конфетти", "Confetti"),
        "Bokeh" => T("Боке", "Bokeh"),
        "Geometric" => T("Геометрия", "Geometry"),
        "Orbs" => T("Светящиеся сферы", "Glowing orbs"),
        "Energy" => T("Энергия", "Energy"),
        "Spectrum" => T("Спектр", "Spectrum"),
        _ => "GLSL"
    };

    private string NewFolder()
    {
        string folder = Path.Combine(workspace, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private Task RunCommand(Func<CancellationToken, Task> command) => session.Run(async token =>
    {
        IsEnabled = false;
        try { await command(token); }
        finally { if (!session.Closed) IsEnabled = true; }
    });

    private async Task Add(string kind, CancellationToken token)
    {
        if (model.Count >= 40) return;
        var layer = new SceneLayer { Kind = kind, Text = kind == "Text" ? T("Ваш текст", "Your text") : "" };
        if (kind is "Image" or "Video" or "GLSL")
        {
            var picker = new OpenFileDialog
            {
                Filter = kind switch
                {
                    "Image" => "Image|*.jpg;*.jpeg;*.png;*.gif;*.webp;*.bmp",
                    "Video" => "Video|*.mp4;*.webm;*.mov",
                    _ => "Fragment shader|*.glsl;*.frag"
                }
            };
            if (picker.ShowDialog(owner) != true) return;
            string ext = Path.GetExtension(picker.FileName).ToLowerInvariant();
            if (!AssetAllowed(kind, ext)) throw new InvalidDataException(T("Неверный формат слоя.", "Unsupported layer format."));
            layer.Asset = "asset-" + Guid.NewGuid().ToString("N") + ext;
            await using var source = File.OpenRead(picker.FileName);
            await Importer.CopyBounded(source, Path.Combine(projectFolder, layer.Asset),
                    kind == "GLSL" ? 128 * 1024 : AssetLimit, token);
        }
        token.ThrowIfCancellationRequested();
        RecordLayerList();
        model.Add(layer);
        layers.SelectedItem = layer;
        modified = true;
    }

    private void BeginLayerDrag(object sender, MouseButtonEventArgs e)
    {
        if (dragToken is not null) return;
        var row = ItemsControl.ContainerFromElement(layers, e.OriginalSource as DependencyObject) as ListBoxItem;
        dragLayer = row?.DataContext as SceneLayer;
        dragStart = e.GetPosition(layers);
    }

    private void StartLayerDrag(object sender, MouseEventArgs e)
    {
        if (dragToken is not null || dragLayer is null || session.Closed || !IsEnabled) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            dragLayer = null;
            return;
        }
        Point position = e.GetPosition(layers);
        if (Math.Abs(position.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        dragToken = Guid.NewGuid().ToString("N");
        try
        {
            var data = new DataObject();
            data.SetData(LayerDragFormat, dragToken, false);
            DragDrop.DoDragDrop(layers, data, DragDropEffects.Move);
        }
        finally
        {
            dragToken = null;
            dragLayer = null;
        }
    }

    private (int From, int To)? LayerDropIndices(DragEventArgs e)
    {
        if (session.Closed || !IsEnabled || dragLayer is null || dragToken is null ||
            (e.AllowedEffects & DragDropEffects.Move) == 0 ||
            e.Data.GetData(LayerDragFormat, false) as string != dragToken) return null;
        Point position = e.GetPosition(layers);
        if (!new Rect(layers.RenderSize).Contains(position)) return null;
        int from = model.IndexOf(dragLayer);
        if (from < 0) return null;
        var row = ItemsControl.ContainerFromElement(layers, e.OriginalSource as DependencyObject) as ListBoxItem;
        int target = -1;
        if (row is not null && (row.DataContext is not SceneLayer targetLayer ||
            (target = model.IndexOf(targetLayer)) < 0)) return null;
        bool after = row is not null && e.GetPosition(row).Y >= row.ActualHeight / 2;
        return (from, SceneLayerOrder.DestinationIndex(from, target, after, model.Count));
    }

    private void Move(int step) => MoveLayer(layers.SelectedIndex, layers.SelectedIndex + step);

    private bool MoveLayer(int from, int to)
    {
        if (!SceneLayerOrder.Move(model, from, to, RecordLayerList)) return false;
        layers.SelectedIndex = to;
        modified = true;
        return true;
    }

    private void Duplicate()
    {
        int index = layers.SelectedIndex;
        if (index < 0 || index >= model.Count || model.Count >= 40) return;

        var source = model[index];
        var copy = new SceneLayer
        {
            Kind = source.Kind,
            Text = source.Text,
            TargetDate = source.TargetDate,
            Asset = source.Asset,
            Color = source.Color,
            X = source.X,
            Y = source.Y,
            Scale = source.Scale,
            Opacity = source.Opacity,
            Motion = source.Motion,
            Parallax = source.Parallax,
            Audio = source.Audio,
            Glow = source.Glow
        };

        RecordLayerList();
        model.Insert(index + 1, copy);
        layers.SelectedIndex = index + 1;
        modified = true;
    }

    private LayerListState CaptureLayerList() => new(model.ToArray(), layers.SelectedIndex);

    private void RecordLayerList()
    {
        layerHistory.Record(CaptureLayerList());
        RefreshLayerHistoryButtons();
    }

    private void RestoreLayerList(LayerListState state)
    {
        model.Clear();
        foreach (var layer in state.Layers) model.Add(layer);
        layers.SelectedIndex = state.SelectedIndex;
        modified = true;
        RefreshLayerHistoryButtons();
    }

    private void RefreshLayerHistoryButtons()
    {
        undoLayers.IsEnabled = layerHistory.CanUndo;
        redoLayers.IsEnabled = layerHistory.CanRedo;
    }

    private void ShowLayer()
    {
        properties.Children.Clear();
        if (layers.SelectedItem is not SceneLayer layer) return;
        properties.Children.Add(Label(TypeLabel(layer.Kind), 19, true));
        var fields = new WrapPanel();
        if (layer.Kind == "Text")
        {
            var text = new TextBox { Text = layer.Text, MinWidth = 240, MaxLength = 250 };
            text.TextChanged += (_, _) => { layer.Text = text.Text; modified = true; };
            fields.Children.Add(Field(T("Текст", "Text"), text));
        }
        if (layer.Kind == "Countdown")
        {
            DateTime selectedDate = DateTime.TryParseExact(layer.TargetDate, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime savedDate)
                ? savedDate : DateTime.Today.AddDays(7);
            var targetDate = new DatePicker { SelectedDate = selectedDate, Width = 150 };
            targetDate.SelectedDateChanged += (_, _) =>
            {
                if (targetDate.SelectedDate is { } value)
                {
                    layer.TargetDate = value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    modified = true;
                }
            };
            fields.Children.Add(Field(T("Дата события", "Target date"), targetDate));
        }
        var color = new TextBox { Text = layer.Color, Width = 90, MaxLength = 7 };
        color.TextChanged += (_, _) =>
        {
            if (!ValidColor(color.Text)) return;
            layer.Color = color.Text;
            modified = true;
        };
        fields.Children.Add(Field(T("Цвет · #RRGGBB", "Color · #RRGGBB"), color));
        AddSlider(T("Позиция X", "Position X"), 0, 1, layer.X, value => layer.X = value);
        AddSlider(T("Позиция Y", "Position Y"), 0, 1, layer.Y, value => layer.Y = value);
        AddSlider(T("Масштаб", "Scale"), .1, 3, layer.Scale, value => layer.Scale = value);
        AddSlider(T("Непрозрачность", "Opacity"), 0, 1, layer.Opacity, value => layer.Opacity = value);
        AddSlider(T("Движение", "Motion"), 0, 2, layer.Motion, value => layer.Motion = value);
        AddSlider(T("Курсор / параллакс", "Pointer / parallax"), 0, 2, layer.Parallax, value => layer.Parallax = value);
        AddSlider(T("Реакция на звук", "Audio response"), 0, 2, layer.Audio, value => layer.Audio = value);
        AddSlider(T("Свечение", "Glow"), 0, 1, layer.Glow, value => layer.Glow = value);
        properties.Children.Add(fields);

        void AddSlider(string label, double min, double max, double value, Action<double> update)
        {
            var slider = new Slider { Minimum = min, Maximum = max, Width = 130, Value = value };
            var field = Field($"{label} · {value:F2}", slider);
            slider.ValueChanged += (_, _) =>
            {
                update(slider.Value);
                ((TextBlock)field.Children[0]).Text = $"{label} · {slider.Value:F2}";
                modified = true;
            };
            fields.Children.Add(field);
        }
    }

    private static bool ValidColor(string? value) => value is not null && Regex.IsMatch(value, "^#[a-f0-9]{6}$", RegexOptions.IgnoreCase);
    private static bool AssetAllowed(string kind, string ext) => kind switch
    {
        "Image" => ext is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp",
        "Video" => ext is ".mp4" or ".webm" or ".mov",
        "GLSL" => ext is ".glsl" or ".frag",
        _ => false
    };

    private SceneProject Snapshot() => new()
    {
        Name = string.IsNullOrWhiteSpace(title.Text) ? T("Новая сцена", "New scene") : title.Text.Trim(),
        Background = ValidColor(background.Text) ? background.Text : "#0e1024",
        Layers = model.ToList()
    };

    private async Task<string> WriteProject(SceneProject project, string from, string folder, CancellationToken token)
    {
        string entry = Path.Combine(folder, "index.html");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Wallpapers", "editor", "index.html"), entry, true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Wallpapers", "editor", "scene.js"), Path.Combine(folder, "scene.js"), true);
        string json = JsonSerializer.Serialize(project, JsonSerializerOptions.Web);
        await File.WriteAllTextAsync(Path.Combine(folder, "project.json"), json, token);
        await File.WriteAllTextAsync(Path.Combine(folder, "project.js"), "window.sceneProject = " + json + ";", token);
        if (from == folder) return entry;
        foreach (string asset in project.Layers.Select(layer => layer.Asset).Where(asset => asset.Length > 0).Distinct())
        {
            await using var input = File.OpenRead(Path.Combine(from, asset));
            await Importer.CopyBounded(input, Path.Combine(folder, asset), AssetLimit, token);
        }
        return entry;
    }

    private async Task StartPreview(CancellationToken token)
    {
        StopPreview();
        long generation = previewGeneration;
        var project = Snapshot();
        string path = await WriteProject(project, projectFolder, projectFolder, token);
        if (token.IsCancellationRequested || generation != previewGeneration || !IsVisible) return;
        var target = new Surface();
        surface = target;
        engine.SetAudioPreview(true);
        previewBox.Child = target.View;
        lastProject = null;
        try
        {
            var web = await engine.EnvironmentTask().WaitAsync(token);
            if (surface != target) return;
            await target.Open(web, new Wallpaper("editor-preview", project.Name, "Abstract", path, false, false)).WaitAsync(token);
            if (surface == target) timer.Start();
        }
        catch
        {
            if (surface != target) return;
            StopPreview();
            throw;
        }
    }

    private void RefreshPreview()
    {
        if (surface is not { } current || current.Failed) return;
        if (modified || lastProject is null)
        {
            lastProject = JsonSerializer.Serialize(new { project = Snapshot() }, JsonSerializerOptions.Web);
            modified = false;
        }
        if (lastProject is not null) owner.Safe(() => current.SendProject(lastProject));
        var pointer = Mouse.GetPosition(previewBox);
        _ = current.Update(store.Settings, false, Math.Clamp(pointer.X / Math.Max(1, previewBox.ActualWidth), 0, 1),
            Math.Clamp(pointer.Y / Math.Max(1, previewBox.ActualHeight), 0, 1), engine.AudioLevel);
    }

    private async Task Save(CancellationToken token)
    {
        var project = Snapshot();
        string from = projectFolder;
        await importer.Stage(project.Name, directory => WriteProject(project, from, directory, token), token);
        owner.Say(T("Проект добавлен в «Мои обои».", "Project added to My wallpapers."));
    }

    private async Task Export(CancellationToken token)
    {
        var picker = new SaveFileDialog { FileName = "LiveDesk-Project.zip", Filter = "ZIP|*.zip" };
        if (picker.ShowDialog(owner) != true) return;
        string folder = NewFolder();
        string temporary = picker.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await WriteProject(Snapshot(), projectFolder, folder, token);
            await ZipFile.CreateFromDirectoryAsync(folder, temporary, token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, picker.FileName, true);
            owner.Say(T("Проект экспортирован.", "Project exported."));
        }
        finally
        {
            File.Delete(temporary);
            Directory.Delete(folder, true);
        }
    }

    private async Task OpenProject(CancellationToken token)
    {
        var picker = new OpenFileDialog { Filter = "ZIP|*.zip" };
        if (picker.ShowDialog(owner) != true) return;
        string folder = NewFolder();
        try
        {
            await Importer.Extract(picker.FileName, folder, token);
            string manifest = Path.Combine(folder, "project.json");
            if (!File.Exists(manifest) || new FileInfo(manifest).Length > 128 * 1024)
                throw new InvalidDataException(T("Некорректный файл проекта.", "Invalid project file."));
            var project = JsonSerializer.Deserialize<SceneProject>(await File.ReadAllTextAsync(manifest, token), JsonSerializerOptions.Web);
            if (project is null || project.Version != "1" || project.Name is null || project.Name.Length > 100 ||
                !ValidColor(project.Background) || project.Layers is null || project.Layers.Count > 40 ||
                project.Layers.Any(layer => !ValidLayer(layer, folder)))
                throw new InvalidDataException(T("Некорректный файл проекта.", "Invalid project file."));
            token.ThrowIfCancellationRequested();
            string safe = NewFolder();
            foreach (string asset in project.Layers.Select(layer => layer.Asset).Where(asset => asset.Length > 0).Distinct())
                File.Move(Path.Combine(folder, asset), Path.Combine(safe, asset));
            StopPreview();
            Directory.Delete(projectFolder, true);
            projectFolder = safe;
            layerHistory.Clear();
            RefreshLayerHistoryButtons();
            title.Text = project.Name;
            background.Text = project.Background;
            model.Clear();
            foreach (var layer in project.Layers) model.Add(layer);
            if (model.Count > 0) layers.SelectedIndex = 0;
            modified = true;
            await StartPreview(token);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static bool ValidLayer(SceneLayer? layer, string folder)
    {
        if (layer is null || !Types.Contains(layer.Kind) || layer.Text is null || layer.Text.Length > 250 || layer.TargetDate is null || layer.TargetDate.Length > 10 ||
            layer.Asset is null || !ValidColor(layer.Color)) return false;
        if (layer.Kind is "Image" or "Video" or "GLSL")
        {
            if (!Regex.IsMatch(layer.Asset, "^asset-[0-9a-f]{32}\\.[a-z0-9]+$") ||
                !AssetAllowed(layer.Kind, Path.GetExtension(layer.Asset)) || !File.Exists(Path.Combine(folder, layer.Asset)))
                return false;
        }
        else if (layer.Asset.Length > 0) return false;
        if (layer.Kind == "Countdown" && !DateTime.TryParseExact(layer.TargetDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return false;
        return layer.X is >= 0 and <= 1 && layer.Y is >= 0 and <= 1 &&
            layer.Scale is >= .1 and <= 3 && layer.Opacity is >= 0 and <= 1 &&
            layer.Motion is >= 0 and <= 2 && layer.Parallax is >= 0 and <= 2 &&
            layer.Audio is >= 0 and <= 2 && layer.Glow is >= 0 and <= 1;
    }

    public void StopPreview()
    {
        previewGeneration++;
        timer?.Stop();
        previewBox.Child = null;
        if (surface is null) return;
        surface.Dispose();
        surface = null;
        engine.SetAudioPreview(false);
    }

    public Task WhenIdle => session.WhenIdle;

    public void Dispose()
    {
        StopPreview();
        session.Dispose();
    }

    private void RemoveWorkspace()
    {
        try { Directory.Delete(workspace, true); }
        catch (DirectoryNotFoundException) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            engine.LogDiagnostic("Не удалось удалить временные файлы редактора: " + error.Message);
        }
    }
}
