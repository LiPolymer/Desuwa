using Desuwa.Framework.Editing;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Modifiers;
using Desuwa.Framework.Runtime;
using Desuwa.CorePlugin.Controls;

namespace Desuwa.CorePlugin.Modifiers.Appearance;

public sealed partial class PaddingModifier : Modifier {
    [ObservableProperty] public partial double Left { get; set; } = 16;
    [ObservableProperty] public partial double Top { get; set; } = 16;
    [ObservableProperty] public partial double Right { get; set; } = 16;
    [ObservableProperty] public partial double Bottom { get; set; } = 16;

    internal Thickness Insets => new(Left, Top, Right, Bottom);
}

internal sealed class PaddingRuntime : Decorator, IModifierRuntime<PaddingModifier> {
    public Decorator Mount(PaddingModifier model, ModifierContext context) => this;
    public void Update(PaddingModifier model) => Padding = model.Insets;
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
            Children = { _left, _right, _top, _bottom }
        };
    }

    protected override void ShowValues(PaddingModifier target) {
        _left.Value = target.Left;
        _top.Value = target.Top;
        _right.Value = target.Right;
        _bottom.Value = target.Bottom;
    }
}
