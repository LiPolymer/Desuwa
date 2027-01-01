using System.Collections.Immutable;
using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Paint;

public sealed class BrushEditor : UserControl, IEmbeddedToolSource {
    public static readonly StyledProperty<BrushSpec?> ValueProperty = AvaloniaProperty.Register<BrushEditor, BrushSpec?>(
        nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    internal enum Kind { None, Solid, Linear, Radial, Image, Acrylic }
    internal static readonly SegmentedOption[] Modes = [
        new("无", static () => ModeIcon(Icon.Prohibited)),
        new("纯色", static () => ModeIcon(Icon.PaintBucket)),
        new("线性渐变", static () => new Border { Classes = { "gradientIcon", "linear" } }),
        new("径向渐变", static () => new Border { Classes = { "gradientIcon", "radial" } }),
        new("图片", static () => ModeIcon(Icon.Image)),
        new("亚克力", static () => ModeIcon(Icon.Blur))
    ];
    internal static readonly SegmentedOption[] ModesWithoutAcrylic = Modes[..^1];

    static FluentIcon ModeIcon(Icon icon) => new() { Icon = icon, FontSize = 18 };

    internal static readonly DrawingBrush Checker = new() {
        Drawing = new GeometryDrawing { Brush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
            Geometry = Geometry.Parse("M0 0H6V6H0Z M6 6H12V12H6Z") },
        DestinationRect = new RelativeRect(0, 0, 12, 12, RelativeUnit.Absolute), TileMode = TileMode.Tile
    };

    readonly BrushSurface _swatch = new() { Width = 32, Height = 18, CornerRadius = new CornerRadius(3) };
    readonly TextBlock _caption = new() {
        Text = Modes[(int)Kind.None].Label, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
    };
    BrushEditorWindow? _window;
    BrushEditorPanel? _panel;
    IDisposable? _gizmo;
    CancellationTokenRegistration _lifetime;
    int _selectedStop;
    Guid _preferredStop;
    ImmutableList<BrushStopModel> _observedStops = [];
    readonly TextBlock _summary = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, IsVisible = false };
    int _driverCount;

    public BrushEditor() {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(_summary, 2);
        row.Children.Add(_summary);
        row.Children.Add(new Border { Background = Checker, CornerRadius = _swatch.CornerRadius, Child = _swatch });
        Grid.SetColumn(_caption, 1);
        row.Children.Add(_caption);
        var button = new Button {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(button, "编辑画刷");
        ToolTip.SetTip(button, "编辑画刷");
        button.Click += (_, _) => Open();
        Content = button;
    }

    public BrushSpec? Value {
        get => GetValue(ValueProperty);
        set {
            // The model assigns document identities to newly inserted stops.
            if (Model is { } model) {
                model.Value = value;
                value = model.Value;
            }
            if (Value != value) SetCurrentValue(ValueProperty, value);
        }
    }

    public BrushModel? Model {
        get;
        set {
            if (field == value) return;
            CloseTool();
            if (field != null) {
                field.Stops.PropertyChanged -= OnStopsChanged;
                field.Drivers.Changed -= UpdateSummary;
            }
            field = value;
            if (field == null) FieldHost.ClearTarget(this);
            else {
                FieldHost.Identify(this, field, null);
                field.Stops.PropertyChanged += OnStopsChanged;
                field.Drivers.Changed += UpdateSummary;
            }
            ObserveStops();
            UpdateSummary();
        }
    }

    void OnStopsChanged(object? sender, PropertyChangedEventArgs e) {
        if (!ObserveStops()) return;
        UpdateSummary();
        _panel?.RefreshDrivers();
    }

    bool ObserveStops() {
        var stops = Model?.Stops.Items ?? ImmutableList<BrushStopModel>.Empty;
        if (_observedStops == stops) return false;
        foreach (var stop in _observedStops) stop.Drivers.Changed -= UpdateSummary;
        _observedStops = stops;
        foreach (var stop in stops) stop.Drivers.Changed += UpdateSummary;
        return true;
    }

    void UpdateSummary() {
        int count = 0;
        if (Context is { } context && Model is { Kind: not BrushKind.None } model) {
            count = context.CountActiveDriverSlots(model);
            if (model.IsGradient)
                foreach (var stop in _observedStops) count += context.CountActiveDriverSlots(stop);
        }
        if (count == _driverCount) return;
        _driverCount = count;
        _summary.IsVisible = count > 0;
        _summary.Text = $"fx {count}";
        AutomationProperties.SetName(_summary, $"{count} 个已驱动字段");
    }

    internal IServiceProvider? ParameterServices {
        get;
        init {
            field = value;
            if (Context == null) _swatch.Services = value;
        }
    }

    public InspectorContext? Context {
        get;
        set {
            if (field == value) return;
            CloseTool();
            field = value;
            _swatch.Services = value?.Services;
            UpdateSummary();
        }
    }

    public Func<ElementHost, Control?>? ResolveTarget {
        get;
        set {
            if (field == value) return;
            CloseTool();
            field = value;
        }
    }

    internal Func<Control, BrushResolver?>? ResolveSlot { get; init; }
    public bool AllowAcrylic { get; init; }

    internal Kind CurrentKind => Value switch {
        null => Kind.None, SolidSpec => Kind.Solid, LinearSpec => Kind.Linear, RadialSpec => Kind.Radial,
        ImageSpec => Kind.Image, AcrylicSpec => Kind.Acrylic, _ => throw new NotSupportedException()
    };

    internal event Action? SelectedStopChanged;
    internal int SelectedStop {
        get => _selectedStop;
        set {
            if (Value is not GradientSpec gradient) return;
            var index = Math.Clamp(value, 0, gradient.Stops.Length - 1);
            _preferredStop = gradient.Stops[index].Key;
            if (_selectedStop == index) return;
            _selectedStop = index;
            _panel?.Refresh();
            SelectedStopChanged?.Invoke();
        }
    }

    internal Guid SelectedKey => Value is GradientSpec gradient ? gradient.Stops[_selectedStop].Key : Guid.Empty;

    int ResolveSelection() {
        if (Value is not GradientSpec gradient) return 0;
        var stops = gradient.Stops;
        if (_preferredStop == Guid.Empty) _preferredStop = stops[0].Key;
        if (_selectedStop < stops.Length && stops[_selectedStop].Key == _preferredStop) return _selectedStop;
        for (int i = 0; i < stops.Length; i++)
            if (stops[i].Key == _preferredStop) return i;
        // Keep the missing key so undoing a removal restores the selection.
        return Math.Min(_selectedStop, stops.Length - 1);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        var previous = _selectedStop;
        if (change.Property == ValueProperty) _selectedStop = ResolveSelection();
        base.OnPropertyChanged(change);
        if (change.Property != ValueProperty) return;
        _swatch.Value = Value;
        _caption.Text = Modes[(int)CurrentKind].Label;
        if (change.OldValue?.GetType() != Value?.GetType()) UpdateSummary();
        _panel?.Refresh();
        UpdateGizmo();
        if (_selectedStop != previous)
            SelectedStopChanged?.Invoke();
    }

    void Open() {
        if (Context?.Lifetime.IsCancellationRequested == true) return;
        var top = TopLevel.GetTopLevel(this);
        if (top is IEmbeddedToolHost host) {
            host.TryOpenTool(this);
            return;
        }
        if (_window != null) {
            _window.Activate();
            return;
        }
        if (top is not Window owner) return;
        owner.OwnedWindows.OfType<BrushEditorWindow>().FirstOrDefault()?.Close();
        var window = new BrushEditorWindow();
        _window = window;
        Mount(panel => {
            window.Body = panel;
            window.Closed += (_, _) => panel.Dispose();
            window.ShowBeside(owner);
        }, window);
    }

    public bool MatchesTool(IDrivable model, string? fieldId) => ReferenceEquals(Model, model) && fieldId == null;

    public IDisposable MountTool(Action<Control> present, string? fieldId = null) => Mount(present, null);

    IDisposable Mount(Action<BrushEditorPanel> present, BrushEditorWindow? window) {
        if (_panel != null) throw new InvalidOperationException("画刷编辑器已打开。");
        var panel = new BrushEditorPanel { ModeName = window?.ModeName };
        _panel = panel;
        try {
            panel.Attach(this, embedded: window == null);
            present(panel);
            if (Context is { } context && _panel == panel) {
                UpdateGizmo();
                _lifetime = context.Lifetime.Register(() => {
                    void CloseCurrent() { if (_panel == panel) CloseTool(); }
                    if (Dispatcher.UIThread.CheckAccess()) CloseCurrent();
                    else Dispatcher.UIThread.Post(CloseCurrent);
                });
            }
            return panel;
        } catch {
            panel.Dispose();
            throw;
        }
    }

    void CloseTool() {
        if (_window != null) _window.Close();
        else _panel?.Dispose();
    }

    internal void ReleasePanel(BrushEditorPanel panel) {
        if (_panel != panel) return;
        _panel = null;
        _window = null;
        _lifetime.Dispose();
        _gizmo?.Dispose();
        _gizmo = null;
    }

    // Opening a solid swatch should not take placement controls off the canvas.
    void UpdateGizmo() {
        if (_panel is null || Context is not { } context || context.Lifetime.IsCancellationRequested)
            return;
        if (ResolveTarget is { } resolve && (Value is GradientSpec or ImageSpec { Source: not null } ||
            Value is ImageSpec && Model?.Drivers.Get("source").Count > 0))
            _gizmo ??= context.RequestGizmo<BrushEditor, BrushGizmo>(this, resolve);
        else {
            _gizmo?.Dispose();
            _gizmo = null;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        _window?.Close();
        base.OnDetachedFromVisualTree(e);
    }
}
