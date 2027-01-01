using System.Collections.Immutable;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;
using Kind = Desuwa.CorePlugin.Paint.BrushEditor.Kind;

namespace Desuwa.CorePlugin.Paint;

public partial class BrushEditorPanel : UserControl, IToolAnchorProvider, IDisposable {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    BrushEditor _editor = null!;
    BrushResolver? _slot;
    BrushEditorStops _stops = null!;
    SegmentedChoice _modes = null!;
    bool _hasAcrylic;
    Kind? _kind;
    readonly List<IDisposable> _brushBindings = [];
    BrushStopModel? _boundStop;
    IDisposable? _stopColor, _stopOffset;
    bool _refreshing;
    bool _disposed;
    bool CanEdit => !_disposed && !_refreshing && IsVisible && _editor.Context?.Lifetime.IsCancellationRequested != true;
    BrushSpec? Editing => CanEdit ? _editor.Value : null;

    public BrushEditorPanel() => InitializeComponent();

    internal TextBlock? ModeName { get; init; }

    public Control? FindAnchor(string key) => key switch {
        "stops" when StopFields.IsVisible => _stops,
        "color" when ColorFields.IsVisible => Picker,
        "opacity" when OpacityField.IsVisible => Alpha,
        "start" when _kind == Kind.Linear => FirstField,
        "end" when _kind == Kind.Linear => SecondField,
        _ => null
    };

    internal void Attach(BrushEditor editor, bool embedded) {
        _editor = editor;
        if (editor.Context?.SelectedHosts.FirstOrDefault() is { } host && editor.ResolveTarget?.Invoke(host) is { } target) {
            _slot = target is BrushSurface surface ? surface.Resolver : editor.ResolveSlot?.Invoke(target);
            if (_slot != null) _slot.ImageSourceChanged += RefreshPreview;
        }
        _stops = new BrushEditorStops(editor);
        StopTrack.Child = _stops;
        PreviewFrame.Background = BrushEditor.Checker;
        Preview.Services = editor.Context?.Services ?? editor.ParameterServices;
        Preview.ImageFailedChanged += RefreshPreviewHint;
        AddHandler(KeyDownEvent, OnGestureKey, RoutingStrategies.Tunnel);
        ConfigureColors();
        ConfigureGradient();
        ConfigureImage(embedded);
        Refresh();
    }

    public void Dispose() {
        if (_disposed) return;
        _disposed = true;
        if (_slot != null) _slot.ImageSourceChanged -= RefreshPreview;
        Preview.ImageFailedChanged -= RefreshPreviewHint;
        ReleaseDrivers();
        _editor?.ReleasePanel(this);
    }

    void ConfigureColors() {
        _hasAcrylic = _editor.AllowAcrylic || _editor.CurrentKind == Kind.Acrylic;
        _modes = new SegmentedChoice(_hasAcrylic ? BrushEditor.Modes : BrushEditor.ModesWithoutAcrylic);
        AutomationProperties.SetName(_modes, "画刷类型");
        ModeHost.Child = _modes;
        _modes.SelectionChanged += index => {
            if (CanEdit)
                ChangeKind((Kind)index);
        };
        ConfigureHex(ColorHex, Picker);
        ConfigureHex(FallbackHex, FallbackPicker);
        Alpha.ValueChanged += (_, e) => {
            if (Editing is { } value)
                _editor.Value = value with { Opacity = e.NewValue / 100 };
        };
        Picker.ColorChanged += (_, e) => {
            var color = e.NewColor;
            switch (Editing) {
                case SolidSpec solid:
                    _editor.Value = solid with { Color = color };
                    break;
                case GradientSpec gradient:
                    int index = _editor.SelectedStop;
                    _editor.Value = gradient with { Stops = gradient.Stops.SetItem(index, gradient.Stops[index] with { Color = color }) };
                    break;
                case AcrylicSpec acrylic:
                    _editor.Value = acrylic with { Tint = color };
                    break;
            }
        };
        FallbackPicker.ColorChanged += (_, e) => {
            if (Editing is AcrylicSpec acrylic)
                _editor.Value = acrylic with { Fallback = e.NewColor };
        };
        Percent<AcrylicSpec>(TintAlpha, (b, n) => b with { TintOpacity = n });
        Percent<AcrylicSpec>(MaterialAlpha, (b, n) => b with { MaterialOpacity = n });
    }

    void ConfigureHex(TextBox box, ColorPicker picker) {
        void ShowColor() {
            var color = picker.Color;
            box.Text = color.A == 255 ? $"#{color.ToUInt32() & 0xFFFFFF:X6}" : $"#{color.ToUInt32():X8}";
        }

        void Commit() {
            var hex = box.Text.AsSpan().Trim();
            if (!hex.IsEmpty && hex[0] == '#')
                hex = hex[1..];
            if (CanEdit && hex.Length is 6 or 8 &&
                uint.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
                picker.Color = Color.FromUInt32(hex.Length == 6 ? value | 0xFF000000 : value);
            ShowColor();
        }

        ShowColor();
        picker.ColorChanged += (_, _) => ShowColor();
        box.LostFocus += (_, _) => Commit();
        box.AddHandler(KeyDownEvent, (_, e) => {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            if (e.Key == Key.Enter) Commit();
            else ShowColor();
            box.SelectAll();
        }, RoutingStrategies.Tunnel);
    }

    void ConfigureGradient() {
        PreviousStop.Click += (_, _) => _editor.SelectedStop--;
        NextStop.Click += (_, _) => _editor.SelectedStop++;
        AddStop.Click += (_, _) => _stops.Add();
        RemoveStop.Click += (_, _) => _stops.Remove();
        ReverseStops.Click += (_, _) => _stops.Reverse();
        StopOffset.ValueChanged += (_, e) => {
            if (Editing is GradientSpec)
                _stops.Move(e.NewValue / 100);
        };
        Coordinate(FirstX, true, true);
        Coordinate(FirstY, true, false);
        Coordinate(SecondX, false, true);
        Coordinate(SecondY, false, false);
        Percent<RadialSpec>(RadiusX, (b, n) => b with { RadiusX = n }, .001, 10);
        Percent<RadialSpec>(RadiusY, (b, n) => b with { RadiusY = n }, .001, 10);
    }

    void Coordinate(ScrubNumber box, bool first, bool horizontal) {
        Point Replace(Point p, double n) => horizontal ? p.WithX(n) : p.WithY(n);
        Percent<GradientSpec>(box, (gradient, n) => gradient switch {
            LinearSpec l when first => l with { Start = Replace(l.Start, n) },
            LinearSpec l => l with { End = Replace(l.End, n) },
            RadialSpec r when first => r with { Center = Replace(r.Center, n) },
            RadialSpec r => r with { Origin = Replace(r.Origin, n) },
            _ => throw new NotSupportedException()
        }, -10, 10);
    }

    void ConfigureImage(bool embedded) {
        if (embedded)
            ImagePicker.IsEnabled = false;
        else if (_editor.Context is { } context)
            ImagePicker.Bind(context.Services, MediaFiles.ImageSlot, context.Lifetime);
        else if (_editor.ParameterServices is { } services)
            ImagePicker.Bind(services, MediaFiles.ImageSlot, CancellationToken.None);
        else
            ImagePicker.IsEnabled = false;
        ImagePicker.ValueChanged += source => {
            if (Editing is ImageSpec image && image.Source != source)
                _editor.Value = image with { Source = source };
        };
        ImageChoice(Fit, ["原始大小", "拉伸填满", "等比适应", "等比填满"], (b, i) => b with { Stretch = Stretches[i] });
        ImageChoice(AlignX, ["左对齐", "居中", "右对齐"], (b, i) => b with { AlignmentX = Horizontal[i] });
        ImageChoice(AlignY, ["顶部对齐", "居中", "底部对齐"], (b, i) => b with { AlignmentY = Vertical[i] });
        Percent<ImageSpec>(Zoom, (b, n) => b with { Zoom = n }, .05, 20);
        Percent<ImageSpec>(ShiftX, (b, n) => b with { OffsetX = n }, -10, 10);
        Percent<ImageSpec>(ShiftY, (b, n) => b with { OffsetY = n }, -10, 10);
    }

    void OnGestureKey(object? sender, KeyEventArgs e) {
        if (e.Key == Key.Escape && (_stops.CancelDrag() || _editor.Context?.CancelGesture() == true))
            e.Handled = true;
    }

    void Percent<T>(ScrubNumber box, Func<T, double, BrushSpec> update, double min = 0, double max = 1) where T : BrushSpec {
        box.Minimum = min * 100;
        box.Maximum = max * 100;
        box.ShowFill = min == 0 && max == 1;
        box.ValueChanged += (_, e) => {
            if (Editing is T value)
                _editor.Value = update(value, e.NewValue / 100);
        };
    }

    void ImageChoice(ComboBox box, string[] labels, Func<ImageSpec, int, ImageSpec> update) {
        box.ItemsSource = labels;
        box.SelectionChanged += (_, _) => {
            if (Editing is ImageSpec image && box.SelectedIndex >= 0)
                _editor.Value = update(image, box.SelectedIndex);
        };
    }

    void ChangeKind(Kind kind) {
        var current = _editor.Value;
        if (kind == _editor.CurrentKind) return;
        var color = current switch {
            SolidSpec solid => solid.Color,
            AcrylicSpec acrylic => acrylic.Tint,
            GradientSpec gradient => gradient.Stops[_editor.SelectedStop].Color,
            _ => Color.FromRgb(48, 48, 48)
        };
        ImmutableArray<ColorStop> Stops() {
            if (current is GradientSpec gradient) return gradient.Stops;
            if (_editor.Model?.StopValues is { Length: > 0 } saved) return saved;
            return [new(0, color), new(1, color == Colors.White ? Colors.Black : Colors.White)];
        }
        BrushSpec? next = kind switch {
            Kind.None => null,
            Kind.Solid => new SolidSpec(color),
            Kind.Linear => new LinearSpec(Stops(), new Point(0, .5), new Point(1, .5)),
            Kind.Radial => new RadialSpec(Stops(), new Point(.5, .5), new Point(.5, .5), .5, .5),
            Kind.Image => new ImageSpec(null),
            Kind.Acrylic => new AcrylicSpec(color, .6, .5, color),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        _editor.Value = next == null ? null : next with { Opacity = current?.Opacity ?? 1 };
    }

    internal void Refresh() {
        _refreshing = true;
        try {
            var value = _editor.Value;
            if (_kind != _editor.CurrentKind)
                ShowKind(_editor.CurrentKind);
            RefreshDrivers();
            RefreshPreview();
            if (value == null) return;
            Alpha.Value = value.Opacity * 100;
            switch (value) {
                case SolidSpec solid:
                    Picker.Color = solid.Color;
                    break;
                case GradientSpec gradient:
                    var stops = gradient.Stops;
                    var index = _editor.SelectedStop;
                    if (_stops.Refresh(stops, index)) {
                        StopIndex.Text = $"{index + 1} / {stops.Length}";
                        PreviousStop.IsEnabled = index > 0;
                        NextStop.IsEnabled = index < stops.Length - 1;
                        AddStop.IsEnabled = stops.Length < 64;
                        RemoveStop.IsEnabled = stops.Length > 2;
                    }
                    Picker.Color = stops[index].Color;
                    StopOffset.Value = stops[index].Offset * 100;
                    if (gradient is LinearSpec linear) {
                        SetPoints(linear.Start, linear.End);
                    } else if (gradient is RadialSpec radial) {
                        SetPoints(radial.Center, radial.Origin);
                        RadiusX.Value = radial.RadiusX * 100;
                        RadiusY.Value = radial.RadiusY * 100;
                    }
                    break;
                case ImageSpec image:
                    ImagePicker.Value = image.Source as FileReference;
                    Fit.SelectedIndex = Array.IndexOf(Stretches, image.Stretch);
                    AlignX.SelectedIndex = Array.IndexOf(Horizontal, image.AlignmentX);
                    AlignY.SelectedIndex = Array.IndexOf(Vertical, image.AlignmentY);
                    Zoom.Value = image.Zoom * 100;
                    ShiftX.Value = image.OffsetX * 100;
                    ShiftY.Value = image.OffsetY * 100;
                    break;
                case AcrylicSpec acrylic:
                    Picker.Color = acrylic.Tint;
                    FallbackPicker.Color = acrylic.Fallback;
                    TintAlpha.Value = acrylic.TintOpacity * 100;
                    MaterialAlpha.Value = acrylic.MaterialOpacity * 100;
                    break;
            }
        } finally {
            _refreshing = false;
        }
    }

    void ShowKind(Kind kind) {
        ReleaseDrivers();
        _kind = kind;
        if (kind == Kind.Acrylic && !_hasAcrylic) {
            _hasAcrylic = true;
            _modes.SetOptions(BrushEditor.Modes);
        }
        _modes.SelectedIndex = (int)kind;
        if (ModeName != null) ModeName.Text = kind == Kind.None ? "无填充" : BrushEditor.Modes[(int)kind].Label;
        Fields.Offset = default;
        PreviewFrame.Height = kind switch {
            Kind.Image => 132,
            Kind.Linear or Kind.Radial => 96,
            Kind.None => 48,
            _ => 72
        };
        OpacityField.IsVisible = kind != Kind.None;
        StopFields.IsVisible = OffsetField.IsVisible = GeometryFields.IsVisible = kind is Kind.Linear or Kind.Radial;
        RadiusLabel.IsVisible = RadiusXField.IsVisible = RadiusYField.IsVisible = kind == Kind.Radial;
        ImageFields.IsVisible = kind == Kind.Image;
        AcrylicFields.IsVisible = FallbackFields.IsVisible = kind == Kind.Acrylic;
        ColorFields.IsVisible = kind is not (Kind.None or Kind.Image);
        ColorLabel.Text = kind switch { Kind.Linear or Kind.Radial => "色标颜色", Kind.Acrylic => "着色", _ => "颜色" };
        ColorFields.Slot = kind == Kind.Acrylic ? "tint" : "color";
        FirstField.Slot = kind == Kind.Linear ? "start" : "center";
        SecondField.Slot = kind == Kind.Linear ? "end" : "origin";
        AutomationProperties.SetName(ColorHex, $"{ColorLabel.Text} HEX");
        AutomationProperties.SetName(Picker, ColorLabel.Text);
        FirstLabel.Text = kind == Kind.Linear ? "起点" : "中心";
        SecondLabel.Text = kind == Kind.Linear ? "终点" : "焦点";
        AutomationProperties.SetName(FirstX, $"{FirstLabel.Text} X（%）");
        AutomationProperties.SetName(FirstY, $"{FirstLabel.Text} Y（%）");
        AutomationProperties.SetName(SecondX, $"{SecondLabel.Text} X（%）");
        AutomationProperties.SetName(SecondY, $"{SecondLabel.Text} Y（%）");
    }

    void ReleaseDrivers() {
        ReleaseStop();
        foreach (var binding in _brushBindings) binding.Dispose();
        _brushBindings.Clear();
    }

    void ReleaseStop() {
        _stopColor?.Dispose();
        _stopOffset?.Dispose();
        _stopColor = _stopOffset = null;
        _boundStop = null;
    }

    internal void RefreshDrivers() {
        if (_editor.Model is not { } model || _editor.Context is not { } context ||
            context.Lifetime.IsCancellationRequested || _kind is null or Kind.None || _kind != _editor.CurrentKind)
            return;

        void Bind(DriverField field) => _brushBindings.Add(context.BindDriver(field, model));
        if (_brushBindings.Count == 0) {
            Bind(OpacityField);
            switch (_kind) {
                case Kind.Solid:
                    Bind(ColorFields);
                    break;
                case Kind.Linear or Kind.Radial:
                    Bind(FirstField);
                    Bind(SecondField);
                    FieldHost.Identify(FirstX, model, FirstField.Slot);
                    FieldHost.Identify(FirstY, model, FirstField.Slot);
                    FieldHost.Identify(SecondX, model, SecondField.Slot);
                    FieldHost.Identify(SecondY, model, SecondField.Slot);
                    if (_kind == Kind.Radial) {
                        Bind(RadiusXField);
                        Bind(RadiusYField);
                    }
                    break;
                case Kind.Image:
                    Bind(ShiftXField);
                    Bind(ShiftYField);
                    Bind(ImageSourceField);
                    Bind(ZoomField);
                    break;
                case Kind.Acrylic:
                    Bind(ColorFields);
                    Bind(FallbackFields);
                    Bind(TintField);
                    Bind(MaterialField);
                    break;
            }
        }

        if (_kind is not (Kind.Linear or Kind.Radial)) return;
        var key = _editor.SelectedKey;
        if (_boundStop is { } bound && bound.Id == key && bound.Owner == model) return;
        ReleaseStop();
        foreach (var stop in model.Stops.Items) {
            if (stop.Id != key) continue;
            _boundStop = stop;
            _stopColor = context.BindDriver(ColorFields, stop);
            _stopOffset = context.BindDriver(OffsetField, stop);
            break;
        }
    }

    void SetPoints(Point first, Point second) {
        FirstX.Value = first.X * 100;
        FirstY.Value = first.Y * 100;
        SecondX.Value = second.X * 100;
        SecondY.Value = second.Y * 100;
    }

    void RefreshPreview() {
        var value = _editor.Value;
        if (value is ImageSpec image && _slot?.RequestedImage is { } live && image.Source != live.Source)
            value = image with { Source = live.Source };
        Preview.Value = value;
        RefreshPreviewHint();
    }

    void RefreshPreviewHint() {
        PreviewHint.Text = Preview.Value switch {
            null => "无填充",
            ImageSpec { Source: null } => "尚未选择图片",
            ImageSpec when Preview.ImageFailed => "无法读取图片，请重新选择。",
            _ => null
        };
    }
}
