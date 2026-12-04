using System.Collections.ObjectModel;
using System.IO.Compression;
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
    private static readonly string[] Types = ["Text", "Clock", "Image", "Video", "Particles", "Snow", "Rain", "Fog", "Water", "GLSL"];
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
    private readonly SceneHistory<SceneProject> history = new(CloneProject);
    private readonly DispatcherTimer timer;
    private readonly DispatcherTimer historyTimer;
    private readonly Button undoButton;
    private readonly Button redoButton;
    private Surface? surface;
    private bool modified = true;
    private string? lastProject;
    private bool disposed;
    private bool editing;
    private bool restoring;
    private bool historyPending;
    private SceneProject? lastHistoryState;
    private Point dragStart;

    public EditorView(MainWindow owner, Store store, Importer importer, WallpaperEngine engine)
    {
        this.owner = owner;
        this.importer = importer;
        this.engine = engine;
        this.store = store;
        workspace = Path.Combine(store.Root, "Editor", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workspace);
        projectFolder = NewFolder();

        title = new TextBox { Text = T("Новая сцена", "New scene"), MinWidth = 190, MaxLength = 100 };
        background = new TextBox { Text = "#0e1024", Width = 90, MaxLength = 7 };
        title.TextChanged += (_, _) => TrackChange();
        background.TextChanged += (_, _) => TrackChange();
        var header = new WrapPanel();
        header.Children.Add(Field(T("Название проекта", "Project name"), title));
        header.Children.Add(Field(T("Цвет фона · #RRGGBB", "Background · #RRGGBB"), background));
        header.Children.Add(owner.AsyncButton(T("Открыть ZIP проекта", "Open project ZIP"), OpenProject));
        header.Children.Add(owner.AsyncButton(T("Предпросмотр", "Preview"), StartPreview, true));
        header.Children.Add(owner.AsyncButton(T("Сохранить в библиотеку", "Save to library"), Save, true));
        header.Children.Add(owner.AsyncButton(T("Экспорт ZIP", "Export ZIP"), Export));
        Children.Add(header);
        previewBox = Panel();
        previewBox.Height = 260;
        Children.Add(previewBox);

        var commands = new WrapPanel();
        var kind = Choice(Types.Select(TypeLabel));
        commands.Children.Add(kind);
        commands.Children.Add(owner.AsyncButton(T("Добавить слой", "Add layer"), () => Add(Types[kind.SelectedIndex])));
        undoButton = owner.Button(T("Отменить", "Undo"), Undo);
        redoButton = owner.Button(T("Повторить", "Redo"), Redo);
        undoButton.IsEnabled = false;
        redoButton.IsEnabled = false;
        commands.Children.Add(undoButton);
        commands.Children.Add(redoButton);
        commands.Children.Add(owner.Button("↑", () => Move(-1)));
        commands.Children.Add(owner.Button("↓", () => Move(1)));
        commands.Children.Add(owner.Button(T("Удалить слой", "Remove layer"), () =>
        {
            if (layers?.SelectedIndex is >= 0 and int index)
            {
                model.RemoveAt(index);
                if (model.Count > 0) layers.SelectedIndex = Math.Min(index, model.Count - 1);
                TrackChange();
            }
        }));
        Children.Add(commands);
        layers = new ListBox
        {
            Height = 112,
            ItemsSource = model,
            DisplayMemberPath = "Kind",
            AllowDrop = true,
            ToolTip = T("Перетащите слой, чтобы изменить порядок.", "Drag a layer to change its order.")
        };
        Children.Add(layers);
        properties = new StackPanel();
        Children.Add(properties);
        layers.SelectionChanged += (_, _) => ShowLayer();
        layers.PreviewMouseLeftButtonDown += (_, e) => dragStart = e.GetPosition(layers);
        layers.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var item = ItemsControl.ContainerFromElement(layers, e.OriginalSource as DependencyObject) as ListBoxItem;
            if (item?.DataContext is not SceneLayer source) return;
            var position = e.GetPosition(layers);
            if (Math.Abs(position.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(position.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            DragDrop.DoDragDrop(item, source, DragDropEffects.Move);
        };
        layers.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(typeof(SceneLayer)) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        };
        layers.Drop += (_, e) =>
        {
            if (e.Data.GetData(typeof(SceneLayer)) is not SceneLayer source) return;
            int from = model.IndexOf(source);
            if (from < 0) return;
            var target = ItemsControl.ContainerFromElement(layers, e.OriginalSource as DependencyObject) as ListBoxItem;
            int targetIndex = target?.DataContext is SceneLayer targetLayer ? model.IndexOf(targetLayer) : -1;
            if (targetIndex < -1) return;
            bool afterTarget = target is not null && e.GetPosition(target).Y >= target.ActualHeight / 2;
            int to = SceneLayerOrder.DestinationIndex(from, targetIndex, afterTarget, model.Count);
            if (from == to) return;
            model.Move(from, to);
            layers.SelectedItem = source;
            TrackChange();
            e.Handled = true;
        };
        model.Add(new SceneLayer { Kind = "Particles", Motion = .4, Parallax = .4 });
        model.Add(new SceneLayer { Kind = "Clock", Color = "#f4edff", Motion = 0, Glow = .45 });
        layers.SelectedIndex = 1;
        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        timer.Tick += (_, _) => RefreshPreview();
        historyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        historyTimer.Tick += (_, _) =>
        {
            historyTimer.Stop();
            historyPending = false;
            lastHistoryState = CloneProject(Snapshot());
            UpdateHistoryButtons();
        };
        lastHistoryState = CloneProject(Snapshot());
        Focusable = true;
        PreviewKeyDown += HandleEditorShortcut;
    }

    private string T(string ru, string en) => owner.T(ru, en);

    private string TypeLabel(string type) => type switch
    {
        "Text" => T("Текст", "Text"), "Clock" => T("Часы и дата", "Clock and date"),
        "Image" => T("Изображение", "Image"), "Video" => T("Видео", "Video"),
        "Particles" => T("Частицы", "Particles"), "Snow" => T("Снег", "Snow"),
        "Rain" => T("Дождь", "Rain"), "Fog" => T("Туман", "Fog"),
        "Water" => T("Вода", "Water"), _ => "GLSL"
    };

    private string NewFolder()
    {
        string folder = Path.Combine(workspace, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private async Task Add(string kind)
    {
        if (editing || model.Count >= 40) return;
        editing = true;
        var layer = new SceneLayer { Kind = kind, Text = kind == "Text" ? T("Ваш текст", "Your text") : "" };
        try
        {
            if (kind is "Image" or "Video" or "GLSL")
            {
                var picker = new OpenFileDialog
                {
                    Filter = kind switch
                    {
                        "Image" => "Image|*.jpg;*.jpeg;*.png;*.gif",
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
                    kind == "GLSL" ? 128 * 1024 : AssetLimit, CancellationToken.None);
            }
            if (disposed) return;
            model.Add(layer);
            layers.SelectedItem = layer;
            TrackChange();
        }
        finally { editing = false; }
    }

    private void Move(int step)
    {
        int from = layers.SelectedIndex;
        int to = from + step;
        if (from < 0 || to < 0 || to >= model.Count) return;
        model.Move(from, to);
        layers.SelectedIndex = to;
        TrackChange();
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
            text.TextChanged += (_, _) => { layer.Text = text.Text; TrackChange(); };
            fields.Children.Add(Field(T("Текст", "Text"), text));
        }
        var color = new TextBox { Text = layer.Color, Width = 90, MaxLength = 7 };
        color.TextChanged += (_, _) =>
        {
            if (!ValidColor(color.Text)) return;
            layer.Color = color.Text;
            TrackChange();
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
                TrackChange();
            };
            fields.Children.Add(field);
        }
    }

    private static bool ValidColor(string? value) => value is not null && Regex.IsMatch(value, "^#[a-f0-9]{6}$", RegexOptions.IgnoreCase);
    private static bool AssetAllowed(string kind, string ext) => kind switch
    {
        "Image" => ext is ".jpg" or ".jpeg" or ".png" or ".gif",
        "Video" => ext is ".mp4" or ".webm" or ".mov",
        "GLSL" => ext is ".glsl" or ".frag",
        _ => false
    };

    private static SceneProject CloneProject(SceneProject project) =>
        JsonSerializer.Deserialize<SceneProject>(JsonSerializer.Serialize(project, JsonSerializerOptions.Web), JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("Could not clone the scene project.");

    private void TrackChange()
    {
        if (restoring) return;
        var current = CloneProject(Snapshot());
        if (lastHistoryState is null)
        {
            lastHistoryState = current;
            modified = true;
            return;
        }
        if (!historyPending) history.Record(lastHistoryState);
        lastHistoryState = current;
        historyPending = true;
        historyTimer.Stop();
        historyTimer.Start();
        modified = true;
        UpdateHistoryButtons();
    }

    private void FlushHistoryEdit()
    {
        historyTimer.Stop();
        historyPending = false;
        lastHistoryState = CloneProject(Snapshot());
    }

    private void Undo()
    {
        FlushHistoryEdit();
        if (!history.CanUndo) return;
        ApplyHistoryState(history.Undo(CloneProject(Snapshot())));
    }

    private void Redo()
    {
        FlushHistoryEdit();
        if (!history.CanRedo) return;
        ApplyHistoryState(history.Redo(CloneProject(Snapshot())));
    }

    private void ApplyHistoryState(SceneProject project)
    {
        var restored = CloneProject(project);
        restoring = true;
        try
        {
            title.Text = restored.Name;
            background.Text = restored.Background;
            model.Clear();
            foreach (var layer in restored.Layers) model.Add(layer);
            layers.SelectedIndex = model.Count > 0 ? 0 : -1;
            ShowLayer();
        }
        finally { restoring = false; }
        modified = true;
        lastProject = null;
        lastHistoryState = CloneProject(restored);
        UpdateHistoryButtons();
    }

    private void ResetHistory(SceneProject project)
    {
        history.Clear();
        historyTimer.Stop();
        historyPending = false;
        lastHistoryState = CloneProject(project);
        UpdateHistoryButtons();
    }

    private void UpdateHistoryButtons()
    {
        undoButton.IsEnabled = history.CanUndo;
        redoButton.IsEnabled = history.CanRedo;
    }

    private void HandleEditorShortcut(object sender, KeyEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return;
        if (e.Key == Key.Z && (Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            Redo();
            e.Handled = true;
        }
        else if (e.Key == Key.Z)
        {
            Undo();
            e.Handled = true;
        }
        else if (e.Key == Key.Y)
        {
            Redo();
            e.Handled = true;
        }
    }

    private SceneProject Snapshot() => new()
    {
        Name = string.IsNullOrWhiteSpace(title.Text) ? T("Новая сцена", "New scene") : title.Text.Trim(),
        Background = ValidColor(background.Text) ? background.Text : "#0e1024",
        Layers = model.ToList()
    };

    private async Task<string> WriteProject(SceneProject project, string from, string folder)
    {
        string entry = Path.Combine(folder, "index.html");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Wallpapers", "editor", "index.html"), entry, true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Wallpapers", "editor", "scene.js"), Path.Combine(folder, "scene.js"), true);
        string json = JsonSerializer.Serialize(project, JsonSerializerOptions.Web);
        await File.WriteAllTextAsync(Path.Combine(folder, "project.json"), json);
        await File.WriteAllTextAsync(Path.Combine(folder, "project.js"), "window.sceneProject = " + json + ";");
        if (from == folder) return entry;
        foreach (string asset in project.Layers.Select(layer => layer.Asset).Where(asset => asset.Length > 0).Distinct())
            File.Copy(Path.Combine(from, asset), Path.Combine(folder, asset));
        return entry;
    }

    private async Task StartPreview()
    {
        StopPreview();
        var project = Snapshot();
        string path = await WriteProject(project, projectFolder, projectFolder);
        if (disposed || !IsVisible) return;
        var target = new Surface();
        surface = target;
        engine.SetAudioPreview(true);
        previewBox.Child = target.View;
        lastProject = null;
        try
        {
            var web = await engine.EnvironmentTask();
            if (surface != target) return;
            await target.Open(web, new Wallpaper("editor-preview", project.Name, "Abstract", path, false, false));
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

    private async Task Save()
    {
        var project = Snapshot();
        string from = projectFolder;
        await importer.Stage(project.Name, directory => WriteProject(project, from, directory));
        owner.Say(T("Проект добавлен в «Мои обои».", "Project added to My wallpapers."));
    }

    private async Task Export()
    {
        var picker = new SaveFileDialog { FileName = "LiveDesk-Project.zip", Filter = "ZIP|*.zip" };
        if (picker.ShowDialog(owner) != true) return;
        string folder = NewFolder();
        string temporary = picker.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await WriteProject(Snapshot(), projectFolder, folder);
            await Task.Run(() => ZipFile.CreateFromDirectory(folder, temporary));
            File.Move(temporary, picker.FileName, true);
            owner.Say(T("Проект экспортирован.", "Project exported."));
        }
        finally
        {
            File.Delete(temporary);
            Directory.Delete(folder, true);
        }
    }

    private async Task OpenProject()
    {
        if (editing) return;
        var picker = new OpenFileDialog { Filter = "ZIP|*.zip" };
        if (picker.ShowDialog(owner) != true) return;
        editing = true;
        string folder = NewFolder();
        try
        {
            await Importer.Extract(picker.FileName, folder);
            string manifest = Path.Combine(folder, "project.json");
            if (!File.Exists(manifest) || new FileInfo(manifest).Length > 128 * 1024)
                throw new InvalidDataException(T("Некорректный файл проекта.", "Invalid project file."));
            var project = JsonSerializer.Deserialize<SceneProject>(await File.ReadAllTextAsync(manifest), JsonSerializerOptions.Web);
            if (project is null || project.Version != "1" || project.Name is null || project.Name.Length > 100 ||
                !ValidColor(project.Background) || project.Layers is null || project.Layers.Count > 40 ||
                project.Layers.Any(layer => !ValidLayer(layer, folder)))
                throw new InvalidDataException(T("Некорректный файл проекта.", "Invalid project file."));
            string safe = NewFolder();
            foreach (string asset in project.Layers.Select(layer => layer.Asset).Where(asset => asset.Length > 0).Distinct())
                File.Move(Path.Combine(folder, asset), Path.Combine(safe, asset));
            StopPreview();
            Directory.Delete(projectFolder, true);
            projectFolder = safe;
            ApplyHistoryState(project);
            ResetHistory(project);
            await StartPreview();
        }
        finally
        {
            editing = false;
            Directory.Delete(folder, true);
        }
    }

    private static bool ValidLayer(SceneLayer? layer, string folder)
    {
        if (layer is null || !Types.Contains(layer.Kind) || layer.Text is null || layer.Text.Length > 250 ||
            layer.Asset is null || !ValidColor(layer.Color)) return false;
        if (layer.Kind is "Image" or "Video" or "GLSL")
        {
            if (!Regex.IsMatch(layer.Asset, "^asset-[0-9a-f]{32}\\.[a-z0-9]+$") ||
                !AssetAllowed(layer.Kind, Path.GetExtension(layer.Asset)) || !File.Exists(Path.Combine(folder, layer.Asset)))
                return false;
        }
        else if (layer.Asset.Length > 0) return false;
        return layer.X is >= 0 and <= 1 && layer.Y is >= 0 and <= 1 &&
            layer.Scale is >= .1 and <= 3 && layer.Opacity is >= 0 and <= 1 &&
            layer.Motion is >= 0 and <= 2 && layer.Parallax is >= 0 and <= 2 &&
            layer.Audio is >= 0 and <= 2 && layer.Glow is >= 0 and <= 1;
    }

    public void StopPreview()
    {
        timer?.Stop();
        previewBox.Child = null;
        if (surface is null) return;
        surface.Dispose();
        surface = null;
        engine.SetAudioPreview(false);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        historyTimer.Stop();
        StopPreview();
        try { Directory.Delete(workspace, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
