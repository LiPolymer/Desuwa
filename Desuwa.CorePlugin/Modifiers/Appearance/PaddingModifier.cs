using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;
using Desuwa.CorePlugin.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class PaddingModifier : Modifier {
    internal static readonly ModelField<double> LeftField = new("left", "左内边距", 16, 0, AppearanceModifiers.MaxDip,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("left", "左内边距", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> TopField = new("top", "上内边距", 16, 0, AppearanceModifiers.MaxDip,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("top", "上内边距", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> RightField = new("right", "右内边距", 16, 0, AppearanceModifiers.MaxDip,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("right", "右内边距", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));
    internal static readonly ModelField<double> BottomField = new("bottom", "下内边距", 16, 0, AppearanceModifiers.MaxDip,
        Drivable: true, ShowInInspector: false,
        Slot: DriverSlot.Number("bottom", "下内边距", 0, AppearanceModifiers.MaxDip, "DIP",
            minAmount: -512, maxAmount: 512, defaultAmount: 16, smallChange: 2, largeChange: 10, dragStep: 0.5, format: "0.#"));

    [ObservableProperty] public partial double Left { get; set; } = 16;
    [ObservableProperty] public partial double Top { get; set; } = 16;
    [ObservableProperty] public partial double Right { get; set; } = 16;
    [ObservableProperty] public partial double Bottom { get; set; } = 16;

    internal Thickness Insets => new(Left, Top, Right, Bottom);
}

internal sealed class PaddingRuntime : Decorator, IModifierRuntime<PaddingModifier> {
    PaddingModifier? _model;
    IDriverValues? _drivers;

    public Decorator Mount(PaddingModifier model, ModifierContext context) {
        _model = model;
        _drivers = context.BindDrivers(_ => Apply());
        return this;
    }

    public void Update(PaddingModifier model) {
        _model = model;
        if (_drivers != null)
            _drivers.Suspended = false;
        Apply();
    }

    internal void Preview(Thickness padding) {
        if (_drivers != null)
            _drivers.Suspended = true;
        Padding = padding;
    }

    void Apply() {
        if (_model == null)
            return;
        Padding = new Thickness(
            _drivers?.Get(PaddingModifier.LeftField, _model.Left) ?? _model.Left,
            _drivers?.Get(PaddingModifier.TopField, _model.Top) ?? _model.Top,
            _drivers?.Get(PaddingModifier.RightField, _model.Right) ?? _model.Right,
            _drivers?.Get(PaddingModifier.BottomField, _model.Bottom) ?? _model.Bottom);
    }

    public void Unmount() {
        _drivers = null;
        _model = null;
    }
}

internal sealed class PaddingInspector : AppearanceInspector<PaddingModifier> {
    readonly ScrubNumber _left, _top, _right, _bottom;

    public PaddingInspector() {
        _left = Number("左", static (model, value) => model.Left = value);
        _top = Number("上", static (model, value) => model.Top = value);
        _right = Number("右", static (model, value) => model.Right = value);
        _bottom = Number("下", static (model, value) => model.Bottom = value);
        Content = new UniformGrid {
            Columns = 2, ColumnSpacing = 10, RowSpacing = 8,
            Children = {
                new DriverField(PaddingModifier.LeftField.Id, _left),
                new DriverField(PaddingModifier.RightField.Id, _right),
                new DriverField(PaddingModifier.TopField.Id, _top),
                new DriverField(PaddingModifier.BottomField.Id, _bottom)
            }
        };
    }

    protected override void ShowValues(PaddingModifier target) {
        _left.Value = target.Left;
        _top.Value = target.Top;
        _right.Value = target.Right;
        _bottom.Value = target.Bottom;
    }
}
