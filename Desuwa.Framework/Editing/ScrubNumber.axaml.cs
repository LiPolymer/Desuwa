using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Desuwa.Framework.Editing;

public sealed partial class ScrubNumber : RangeBase {
    public static readonly StyledProperty<string?> LabelProperty =
        AvaloniaProperty.Register<ScrubNumber, string?>(nameof(Label));
    public static readonly StyledProperty<bool> ShowFillProperty =
        AvaloniaProperty.Register<ScrubNumber, bool>(nameof(ShowFill), true);
    public static readonly StyledProperty<bool> IsMixedProperty =
        AvaloniaProperty.Register<ScrubNumber, bool>(nameof(IsMixed), false);

    public string? Label { get => GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public bool ShowFill { get => GetValue(ShowFillProperty); set => SetValue(ShowFillProperty, value); }
    public bool IsMixed { get => GetValue(IsMixedProperty); set => SetValue(IsMixedProperty, value); }
    public double? DragStep { get; set; }
    public int? InputDigits { get; set; }

    /// <summary>Raised when a continuous pointer drag begins.</summary>
    public event Action? DragStarted;

    /// <summary>Raised when a continuous pointer drag finishes.</summary>
    public event Action? DragEnded;

    /// <summary>Raised when a continuous pointer drag is cancelled (e.g., Escape or lost capture).</summary>
    public event Action? DragCancelled;

    /// <summary>Raised on every user-initiated value change (including confirming a value while <see cref="IsMixed"/> was true).</summary>
    public event Action<double>? ValueCommitted;

    // A separate zero section suppresses the sign even when formatting rounds a negative value to zero.
    const string DefaultFormat = "0.##";
    string _displayFormat = DefaultFormat + ";;0";
    public string Format {
        get;
        set {
            field = value;
            _displayFormat = value + ";;0";
            if (_readout != null) UpdateDisplay();
        }
    } = DefaultFormat;

    Border _surface = null!;
    Decorator _editorHost = null!;
    Viewbox _valueHost = null!;
    TextBlock? _caption;
    TextBlock? _readout;
    ScaleTransform _fill = null!;
    IPointer? _pointer;
    double _startValue, _startX, _lastX, _travel;
    bool _dragging;
    bool _startMixed;

    public ScrubNumber() => InitializeComponent();

    protected override AutomationPeer OnCreateAutomationPeer() => new NumberPeer(this);

    sealed class NumberPeer(ScrubNumber owner) : RangeBaseAutomationPeer(owner) {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
        base.OnApplyTemplate(e);
        _surface = e.NameScope.Get<Border>("Surface");
        _editorHost = e.NameScope.Get<Decorator>("EditorHost");
        _valueHost = e.NameScope.Get<Viewbox>("ValueHost");
        _caption = e.NameScope.Get<TextBlock>("Caption");
        _readout = e.NameScope.Get<TextBlock>("Readout");
        _fill = (ScaleTransform)e.NameScope.Get<Grid>("Fill").RenderTransform!;
        e.NameScope.Get<RepeatButton>("Decrease").Click += (_, _) => Step(-SmallChange);
        e.NameScope.Get<RepeatButton>("Increase").Click += (_, _) => Step(SmallChange);
        var handle = e.NameScope.Get<Grid>("Handle");
        handle.PointerPressed += OnHandlePressed;
        ToolTip.SetTip(handle, "左右拖动调整，按住 Shift 精调；单击输入，Esc 取消");
        UpdateDisplay();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change) {
        base.OnPropertyChanged(change);
        if (change.Property == LabelProperty && Label != null)
            AutomationProperties.SetName(this, Label);
        if (change.Property == ValueProperty || change.Property == MinimumProperty || change.Property == MaximumProperty ||
            change.Property == LabelProperty || change.Property == ShowFillProperty || change.Property == IsMixedProperty)
            UpdateDisplay();
    }

    void UpdateDisplay() {
        if (_readout == null) return;
        bool hasLabel = !string.IsNullOrEmpty(Label);
        if (_caption != null) _caption.IsVisible = hasLabel;
        Grid.SetColumn(_valueHost, hasLabel ? 1 : 0);
        if (IsMixed) {
            _readout.Text = "— 混合值 —";
            _readout.Opacity = 0.65;
            _fill.ScaleX = 0;
            return;
        }
        _readout.Opacity = 1;
        _readout.Text = Value.ToString(_displayFormat, CultureInfo.CurrentCulture);
        _fill.ScaleX = ShowFill && double.IsFinite(Minimum) && double.IsFinite(Maximum) && Maximum > Minimum
            ? Math.Clamp((Value - Minimum) / (Maximum - Minimum), 0, 1)
            : 0;
    }

    void SetNumber(double value) {
        var clamped = Math.Clamp(value, Minimum, Maximum);
        bool wasMixed = IsMixed;
        if (wasMixed) IsMixed = false;
        SetCurrentValue(ValueProperty, clamped);
        ValueCommitted?.Invoke(clamped);
    }

    void Step(double delta) => SetNumber(Math.Round(Value + delta, 10));

    void OnHandlePressed(object? sender, PointerPressedEventArgs e) {
        if (_pointer != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        Focus();
        _startValue = Value;
        _startMixed = IsMixed;
        _startX = _lastX = e.GetPosition(this).X;
        _travel = 0;
        _dragging = false;
        e.Pointer.Capture(this);
        if (e.Pointer.Captured == this) _pointer = e.Pointer;
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e) {
        base.OnPointerMoved(e);
        if (e.Pointer != _pointer) return;
        e.Handled = true;
        double x = e.GetPosition(this).X;
        if (!_dragging) {
            if (Math.Abs(x - _startX) < 3) return;
            _dragging = true;
            DragStarted?.Invoke();
        }
        // Integrate movement so changing precision midway doesn't jump to a different value.
        _travel += (x - _lastX) * (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1);
        _lastX = x;
        double tick = DragStep ?? SmallChange;
        if (tick <= 0 || !double.IsFinite(tick)) tick = 0.1;
        bool fillScale = ShowFill && double.IsFinite(Minimum) && double.IsFinite(Maximum) && Maximum > Minimum && Bounds.Width > 0;
        double perDip = fillScale ? (Maximum - Minimum) / Bounds.Width : tick;
        double ticks = Math.Round(_travel * perDip / tick);
        SetNumber(Math.Round(_startValue + ticks * tick, 10));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e) {
        base.OnPointerReleased(e);
        if (e.Pointer != _pointer || e.InitialPressMouseButton != MouseButton.Left) return;
        bool wasDragging = _dragging;
        _pointer = null;
        _dragging = false;
        e.Pointer.Capture(null);
        if (wasDragging) DragEnded?.Invoke();
        else BeginInput();
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) {
        base.OnPointerCaptureLost(e);
        if (e.Pointer == _pointer) CancelDrag();
    }

    void CancelDrag() {
        var pointer = _pointer!;
        bool wasDragging = _dragging;
        _pointer = null;
        _dragging = false;
        if (pointer.Captured == this) pointer.Capture(null);
        if (wasDragging) {
            if (DragCancelled != null) {
                if (_startMixed) IsMixed = true;
                else SetCurrentValue(ValueProperty, _startValue);
                DragCancelled.Invoke();
            } else {
                if (_startMixed) IsMixed = true;
                else SetNumber(_startValue);
                DragEnded?.Invoke();
            }
        }
    }

    protected override void OnKeyDown(KeyEventArgs e) {
        base.OnKeyDown(e);
        if (e.Handled || _editorHost.Child != null) return;
        if (_pointer != null) {
            if (e.Key == Key.Escape) CancelDrag();
            e.Handled = true;
            return;
        }
        switch (e.Key) {
            case Key.Left or Key.Down: Step(-SmallChange); break;
            case Key.Right or Key.Up: Step(SmallChange); break;
            case Key.PageDown: Step(-LargeChange); break;
            case Key.PageUp: Step(LargeChange); break;
            case Key.Home when double.IsFinite(Minimum): SetNumber(Minimum); break;
            case Key.End when double.IsFinite(Maximum): SetNumber(Maximum); break;
            case Key.Enter or Key.F2 or Key.Space: BeginInput(); break;
            default: return;
        }
        e.Handled = true;
    }

    void BeginInput() {
        var input = new TextBox {
            Text = IsMixed ? string.Empty : (Value == 0 ? "0" : Value.ToString(CultureInfo.CurrentCulture)),
            PlaceholderText = IsMixed ? "— 混合值 —" : null,
            TextAlignment = TextAlignment.Center,
            MinWidth = 0, IsTabStop = false
        };
        AutomationProperties.SetName(input, AutomationProperties.GetName(this));
        input.AddHandler(KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
        input.LostFocus += OnInputLostFocus;
        _surface.IsVisible = false;
        _editorHost.Child = input;
        input.Focus();
        input.SelectAll();
    }

    void OnInputKey(object? sender, KeyEventArgs e) {
        if (e.Key is not (Key.Escape or Key.Enter)) return;
        e.Handled = true;
        EndInput(e.Key == Key.Enter);
        Focus();
    }

    void OnInputLostFocus(object? sender, FocusChangedEventArgs e) => EndInput(true);

    void EndInput(bool commit) {
        if (_editorHost.Child is not TextBox input) return;
        input.LostFocus -= OnInputLostFocus;
        _editorHost.Child = null;
        _surface.IsVisible = true;
        if (commit && IsEffectivelyEnabled &&
            (double.TryParse(input.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) ||
             double.TryParse(input.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && double.IsFinite(value))
            SetNumber(InputDigits is { } digits ? Math.Round(value, digits) : value);
    }
}
