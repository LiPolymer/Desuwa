using System.Collections.Immutable;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using FluentAvalonia.UI.Controls;
using Kind = Desuwa.CorePlugin.Paint.BrushEditor.Kind;

namespace Desuwa.CorePlugin.Paint;

public partial class BrushEditorWindow : Window {
    static readonly Stretch[] Stretches = [Stretch.None, Stretch.Fill, Stretch.Uniform, Stretch.UniformToFill];
    static readonly AlignmentX[] Horizontal = [AlignmentX.Left, AlignmentX.Center, AlignmentX.Right];
    static readonly AlignmentY[] Vertical = [AlignmentY.Top, AlignmentY.Center, AlignmentY.Bottom];
    BrushEditor _editor = null!;
    BrushEditorStops _stops = null!;
    Kind? _kind;
    bool _refreshing;
    bool CanEdit => !_refreshing && IsVisible && _editor.Context?.Lifetime.IsCancellationRequested != true;
    BrushSpec? Editing => CanEdit ? _editor.Value : null;

    public BrushEditorWindow() => InitializeComponent();

    internal void ShowFor(BrushEditor editor, Window owner) {
        _editor = editor;
        _stops = new BrushEditorStops(editor);
        StopTrack.Child = _stops;
        PreviewFrame.Background = BrushEditor.Checker;
        Preview.ImageFailedChanged += RefreshPreviewHint;
        Dismiss.Click += (_, _) => Close();
        AddHandler(KeyDownEvent, OnGestureKey, RoutingStrategies.Tunnel);
        KeyDown += (_, e) => {
            if (e.Key == Key.Escape) {
                e.Handled = true;
                Close();
            }
        };
        ConfigureColors();
        ConfigureGradient();
        ConfigureImage();
        Refresh();

        var theme = Bind(RequestedThemeVariantProperty, owner.GetObservable(ActualThemeVariantProperty));
        Closed += (_, _) => theme.Dispose();
        Topmost = owner.Topmost;
        PositionBeside(owner);
        Show(owner);
    }

    void ConfigureColors() {
        TypeChoice.ItemsSource = _editor.AllowAcrylic || _editor.CurrentKind == Kind.Acrylic
            ? BrushEditor.Labels
            : BrushEditor.LabelsWithoutAcrylic;
        TypeChoice.SelectionChanged += (_, _) => {
            if (CanEdit && TypeChoice.SelectedIndex >= 0)
                ChangeKind((Kind)TypeChoice.SelectedIndex);
        };
        AlphaSlider.ValueChanged += (_, e) => {
            if (Editing is { } value)
                _editor.Value = value with { Opacity = e.NewValue / 100 };
        };
        Percent<BrushSpec>(Alpha, (b, n) => b with { Opacity = n });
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

    void ConfigureGradient() {
        PreviousStop.Click += (_, _) => _editor.SelectedStop--;
        NextStop.Click += (_, _) => _editor.SelectedStop++;
        AddStop.Click += (_, _) => _stops.Add();
        RemoveStop.Click += (_, _) => _stops.Remove();
        ReverseStops.Click += (_, _) => _stops.Reverse();
        StopOffset.Minimum = 0;
        StopOffset.Maximum = 100;
        StopOffset.ValueChanged += (_, e) => {
            if (Editing is not GradientSpec) return;
            if (e.NewValue is >= 0 and <= 100) _stops.Move(e.NewValue / 100);
            else Refresh();
        };
        Coordinate(FirstX, true, true);
        Coordinate(FirstY, true, false);
        Coordinate(SecondX, false, true);
        Coordinate(SecondY, false, false);
        Percent<RadialSpec>(RadiusX, (b, n) => b with { RadiusX = n }, .001, 10);
        Percent<RadialSpec>(RadiusY, (b, n) => b with { RadiusY = n }, .001, 10);
    }

    void Coordinate(FANumberBox box, bool first, bool horizontal) {
        Point Replace(Point p, double n) => horizontal ? p.WithX(n) : p.WithY(n);
        Percent<GradientSpec>(box, (gradient, n) => gradient switch {
            LinearSpec l when first => l with { Start = Replace(l.Start, n) },
            LinearSpec l => l with { End = Replace(l.End, n) },
            RadialSpec r when first => r with { Center = Replace(r.Center, n) },
            RadialSpec r => r with { Origin = Replace(r.Origin, n) },
            _ => throw new NotSupportedException()
        }, -10, 10);
    }

    void ConfigureImage() {
        Browse.Click += PickImage;
        ImageChoice(Fit, ["原始大小", "拉伸填满", "等比适应", "等比填满"], (b, i) => b with { Stretch = Stretches[i] });
        ImageChoice(AlignX, ["左对齐", "居中", "右对齐"], (b, i) => b with { AlignmentX = Horizontal[i] });
        ImageChoice(AlignY, ["顶部对齐", "居中", "底部对齐"], (b, i) => b with { AlignmentY = Vertical[i] });
        Percent<ImageSpec>(Zoom, (b, n) => b with { Zoom = n }, .05, 20);
        Percent<ImageSpec>(ShiftX, (b, n) => b with { OffsetX = n }, -10, 10);
        Percent<ImageSpec>(ShiftY, (b, n) => b with { OffsetY = n }, -10, 10);
    }

    void PositionBeside(Window owner) {
        if (owner.Screens.ScreenFromVisual(_editor) is { } screen) {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            MaxHeight = Math.Min(MaxHeight, area.Height / scale);
            Width = Math.Min(Width, area.Width / scale);
            int width = (int)Math.Round(Width * scale);
            int gap = (int)Math.Round(8 * scale);
            int x = owner.Position.X - width - gap;
            if (x < area.X) x = owner.PointToScreen(new Point(owner.Bounds.Width, 0)).X + gap;
            Position = new PixelPoint(Math.Clamp(x, area.X, area.Right - width),
                Math.Clamp(owner.Position.Y, area.Y, area.Bottom - (int)Math.Round(MaxHeight * scale)));
        } else {
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
    }

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnGestureKey(object? sender, KeyEventArgs e) {
        if (e.Key == Key.Escape && (_stops.CancelDrag() || _editor.Context?.CancelGesture() == true))
            e.Handled = true;
    }

    void Percent<T>(FANumberBox box, Func<T, double, BrushSpec> update, double min = 0, double max = 1) where T : BrushSpec {
        box.Minimum = min * 100;
        box.Maximum = max * 100;
        box.ValueChanged += (_, e) => {
            if (Editing is not T value) return;
            if (e.NewValue >= box.Minimum && e.NewValue <= box.Maximum)
                _editor.Value = update(value, e.NewValue / 100);
            else Refresh();
        };
    }

    void ImageChoice(ComboBox box, string[] labels, Func<ImageSpec, int, ImageSpec> update) {
        box.ItemsSource = labels;
        box.SelectionChanged += (_, _) => {
            if (Editing is ImageSpec image && box.SelectedIndex >= 0)
                _editor.Value = update(image, box.SelectedIndex);
        };
    }

    async void PickImage(object? sender, RoutedEventArgs e) {
        if (Editing is not ImageSpec original) return;
        Browse.IsEnabled = false;
        FileNotice.IsVisible = false;
        try {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions {
                Title = "选择图片", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("图片") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.bmp", "*.gif", "*.webp"] }, FilePickerFileTypes.All]
            });
            using var file = files.FirstOrDefault();
            if (file == null || Editing is not ImageSpec image || image.Path != original.Path) return;
            if (file.TryGetLocalPath() is { } path)
                _editor.Value = image with { Path = path };
            else
                ShowFileError("请选择本地图片。");
        } catch (OperationCanceledException) {
            // The native picker was cancelled.
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException) {
            if (Editing is ImageSpec) ShowFileError($"无法选择图片：{ex.Message}");
        } finally {
            Browse.IsEnabled = true;
        }
    }

    void ShowFileError(string message) {
        FileNotice.Text = message;
        FileNotice.IsVisible = true;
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
        ImmutableArray<ColorStop> Stops() => current is GradientSpec gradient ? gradient.Stops :
            [new(0, color), new(1, color == Colors.White ? Colors.Black : Colors.White)];
        BrushSpec? next = kind switch {
            Kind.None => null,
            Kind.Solid => new SolidSpec(color),
            Kind.Linear => new LinearSpec(Stops(), new Point(0, .5), new Point(1, .5)),
            Kind.Radial => new RadialSpec(Stops(), new Point(.5, .5), new Point(.5, .5), .5, .5),
            Kind.Image => new ImageSpec(string.Empty),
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
            Preview.Value = value;
            RefreshPreviewHint();
            if (value == null) return;
            AlphaSlider.Value = Alpha.Value = value.Opacity * 100;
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
                    if (ImagePath.Text != image.Path) {
                        ImagePath.Text = image.Path;
                        ToolTip.SetTip(ImagePath, image.Path);
                        FileNotice.IsVisible = false;
                    }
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
        _kind = kind;
        if (kind == Kind.Acrylic && ReferenceEquals(TypeChoice.ItemsSource, BrushEditor.LabelsWithoutAcrylic))
            TypeChoice.ItemsSource = BrushEditor.Labels;
        TypeChoice.SelectedIndex = (int)kind;
        PreviewFrame.Height = kind == Kind.Image ? 132 : 64;
        OpacityRow.IsVisible = kind != Kind.None;
        StopFields.IsVisible = StopOffset.IsVisible = GeometryFields.IsVisible = kind is Kind.Linear or Kind.Radial;
        RadiusLabel.IsVisible = RadiusX.IsVisible = RadiusY.IsVisible = kind == Kind.Radial;
        ImageFields.IsVisible = kind == Kind.Image;
        AcrylicFields.IsVisible = FallbackFields.IsVisible = kind == Kind.Acrylic;
        ColorFields.IsVisible = kind is not (Kind.None or Kind.Image);
        ColorLabel.Text = kind switch { Kind.Linear or Kind.Radial => "色标颜色", Kind.Acrylic => "着色", _ => "颜色" };
        AutomationProperties.SetName(Picker, ColorLabel.Text);
        FirstLabel.Text = kind == Kind.Linear ? "起点" : "中心";
        SecondLabel.Text = kind == Kind.Linear ? "终点" : "焦点";
        AutomationProperties.SetName(FirstX, $"{FirstLabel.Text} X（%）");
        AutomationProperties.SetName(FirstY, $"{FirstLabel.Text} Y（%）");
        AutomationProperties.SetName(SecondX, $"{SecondLabel.Text} X（%）");
        AutomationProperties.SetName(SecondY, $"{SecondLabel.Text} Y（%）");
    }

    void SetPoints(Point first, Point second) {
        FirstX.Value = first.X * 100;
        FirstY.Value = first.Y * 100;
        SecondX.Value = second.X * 100;
        SecondY.Value = second.Y * 100;
    }

    void RefreshPreviewHint() {
        PreviewHint.Text = _editor.Value switch {
            null => "无填充",
            ImageSpec { Path.Length: 0 } => "尚未选择图片",
            ImageSpec when Preview.ImageFailed => "无法读取图片，请重新选择。",
            _ => null
        };
    }
}
