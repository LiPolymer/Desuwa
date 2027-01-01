using System;
using System.IO;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Services;
using Microsoft.Extensions.Logging;

namespace Desuwa.Editor;

internal sealed class WorkbenchLayout : IDisposable {
    const double Gap = 12, MinTree = 176, MinStage = 400, MinInspector = 336;

    sealed class Preferences {
        public bool LeftVisible { get; set; }
        public bool RightVisible { get; set; } = true;
        public double LeftWidth { get; set; } = 224;
        public double RightWidth { get; set; } = 412;
    }

    readonly Grid _grid;
    readonly Border _left, _right;
    readonly Action _changed;
    readonly string _path;
    readonly Preferences _preferences;
    bool _applying, _dirty, _lessonInspector;

    internal WorkbenchLayout(Grid grid, Border left, Border right, string kind, Action changed, string? directory = null) {
        _grid = grid;
        _left = left;
        _right = right;
        _changed = changed;
        _path = Path.Combine(directory ?? AppSettings.DefaultDirectory, $"workbench-{Uri.EscapeDataString(kind)}.json");
        _preferences = Load() ?? new Preferences { LeftVisible = !kind.Equals("ponder", StringComparison.OrdinalIgnoreCase) };
        Apply();
        grid.SizeChanged += OnSizeChanged;
        grid.ColumnDefinitions[0].PropertyChanged += OnColumnChanged;
        grid.ColumnDefinitions[4].PropertyChanged += OnColumnChanged;
    }

    internal bool LeftVisible {
        get => _preferences.LeftVisible;
        set {
            if (value == LeftVisible) return;
            _preferences.LeftVisible = value;
            _dirty = true;
            Apply();
            _changed();
        }
    }

    internal bool RightVisible {
        get => _preferences.RightVisible || _lessonInspector;
        set {
            if (value == RightVisible) return;
            _lessonInspector = false;
            _preferences.RightVisible = value;
            _dirty = true;
            Apply();
            _changed();
        }
    }

    internal void ResetReveal() {
        if (!_lessonInspector) return;
        _lessonInspector = false;
        Apply();
        _changed();
    }

    // A lesson may reveal a field without changing the user's next workbench session.
    internal void ShowInspector() {
        if (RightVisible) return;
        _lessonInspector = true;
        Apply();
        _changed();
    }

    void OnSizeChanged(object? sender, SizeChangedEventArgs e) {
        if (!e.WidthChanged) return;
        Apply();
        _changed();
    }

    void Apply() {
        // Reserve the stage and inspector first. A temporarily constrained width is never saved.
        double available = _grid.Bounds.Width > 0 ? _grid.Bounds.Width : double.PositiveInfinity;
        double rightGap = RightVisible ? Math.Min(Gap, available) : 0;
        double room = available - rightGap;
        double inspectorMin = RightVisible ? MinInspector : 0;
        bool tree = LeftVisible && room >= MinTree + Gap + MinStage + inspectorMin;
        // If even two panes cannot fit, shrink their minima proportionally.
        double scale = Math.Min(1, room / (MinStage + inspectorMin));
        double stageMin = MinStage * scale;
        inspectorMin *= scale;
        room -= stageMin + (tree ? Gap : 0);
        double inspector = RightVisible ? Math.Clamp(_preferences.RightWidth, inspectorMin,
            Math.Max(inspectorMin, room - (tree ? MinTree : 0))) : 0;
        double treeWidth = tree ? Math.Clamp(_preferences.LeftWidth, MinTree, Math.Max(MinTree, room - inspector)) : 0;

        _applying = true;
        try {
            var columns = _grid.ColumnDefinitions;
            _left.IsVisible = tree;
            _right.IsVisible = RightVisible;
            columns[0].MinWidth = tree ? MinTree : 0;
            columns[0].Width = new GridLength(treeWidth);
            columns[1].Width = new GridLength(tree ? Gap : 0);
            columns[2].MinWidth = stageMin;
            columns[3].Width = new GridLength(rightGap);
            columns[4].MinWidth = inspectorMin;
            columns[4].Width = new GridLength(inspector);
        } finally {
            _applying = false;
        }
    }

    void OnColumnChanged(object? sender, AvaloniaPropertyChangedEventArgs e) {
        if (_applying || e.Property != ColumnDefinition.WidthProperty) return;
        var column = (ColumnDefinition)sender!;
        if (column == _grid.ColumnDefinitions[0]) _preferences.LeftWidth = column.Width.Value;
        else _preferences.RightWidth = column.Width.Value;
        _dirty = true;
        _changed();
    }

    Preferences? Load() {
        try {
            if (!File.Exists(_path)) return null;
            var saved = JsonSerializer.Deserialize<Preferences>(File.ReadAllBytes(_path));
            if (saved is { LeftWidth: > 0 and < double.PositiveInfinity, RightWidth: > 0 and < double.PositiveInfinity })
                return saved;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            AppLogging.CreateLogger<WorkbenchLayout>().LogWarning(ex, "Failed to load workbench layout from '{Path}'.", _path);
        }
        return null;
    }

    public void Dispose() {
        _grid.SizeChanged -= OnSizeChanged;
        _grid.ColumnDefinitions[0].PropertyChanged -= OnColumnChanged;
        _grid.ColumnDefinitions[4].PropertyChanged -= OnColumnChanged;
        if (!_dirty) return;
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            PluginInstallStore.WriteJson(_path, _preferences);
            _dirty = false;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            AppLogging.CreateLogger<WorkbenchLayout>().LogWarning(ex, "Failed to save workbench layout to '{Path}'.", _path);
        }
    }
}
