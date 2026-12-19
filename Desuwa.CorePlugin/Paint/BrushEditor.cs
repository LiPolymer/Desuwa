using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;
using FluentIcons.Avalonia.Fluent;
using FluentIcons.Common;

namespace Desuwa.CorePlugin.Paint;

public sealed class BrushEditor : UserControl {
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
    IDisposable? _gizmo;
    CancellationTokenRegistration _lifetime;
    int _selectedStop;

    public BrushEditor() {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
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
        set => SetCurrentValue(ValueProperty, value);
    }

    public InspectorContext? Context {
        get;
        set {
            if (field == value) return;
            _window?.Close();
            field = value;
            _swatch.Services = value?.Services;
        }
    }

    public Func<ElementHost, Control?>? ResolveTarget {
        get;
        set {
            if (field == value) return;
            _window?.Close();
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
            var index = ClampStop(value);
            if (_selectedStop == index) return;
            _selectedStop = index;
            _window?.Refresh();
            SelectedStopChanged?.Invoke();
        }
    }

    int ClampStop(int index) => Value is GradientSpec gradient ? Math.Clamp(index, 0, gradient.Stops.Length - 1) : 0;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property != ValueProperty) return;
        _swatch.Value = Value;
        _caption.Text = Modes[(int)CurrentKind].Label;
        var previous = _selectedStop;
        _selectedStop = ClampStop(previous);
        _window?.Refresh();
        UpdateGizmo();
        if (_selectedStop != previous)
            SelectedStopChanged?.Invoke();
    }

    void Open() {
        if (_window != null) {
            _window.Activate();
            return;
        }
        if (TopLevel.GetTopLevel(this) is not Window owner || Context?.Lifetime.IsCancellationRequested == true)
            return;
        owner.OwnedWindows.OfType<BrushEditorWindow>().FirstOrDefault()?.Close();
        var window = new BrushEditorWindow();
        _window = window;
        window.Closed += (_, _) => {
            _window = null;
            _lifetime.Dispose();
            _gizmo?.Dispose();
            _gizmo = null;
        };
        window.ShowFor(this, owner);
        if (Context is { } context && _window == window) {
            UpdateGizmo();
            _lifetime = context.Lifetime.Register(() => {
                if (Dispatcher.UIThread.CheckAccess()) window.Close();
                else Dispatcher.UIThread.Post(() => { if (_window == window) window.Close(); });
            });
        }
    }

    // Opening a solid swatch should not take placement controls off the canvas.
    void UpdateGizmo() {
        if (_window is null || Context is not { } context || context.Lifetime.IsCancellationRequested)
            return;
        if (Value is GradientSpec or ImageSpec { Source: not null } && ResolveTarget is { } resolve)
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
