using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Arrangements.Free;

public enum HorizontalPin {
    Left,
    Center,
    Right,
    Stretch,
    Relative
}

public enum VerticalPin {
    Top,
    Center,
    Bottom,
    Stretch,
    Relative
}

public sealed partial class FreePlacement : Placement {
    internal const double MinDimension = 1;
    internal const double MaxDimension = 16384;

    static readonly PropertyType<double> FiniteCoord = Properties.Number.WithValidator(double.IsFinite);
    static readonly PropertyType<double?> DimensionType = Properties.OptionalStruct(
        Properties.Number.WithRange(MinDimension, MaxDimension).WithUnit("DIP"));

    internal static readonly ModelField<HorizontalPin> HorizontalPinField = new(
        "hPin", "水平锚点", Properties.Enum<HorizontalPin>(), HorizontalPin.Left, showInInspector: false);
    internal static readonly ModelField<VerticalPin> VerticalPinField = new(
        "vPin", "垂直锚点", Properties.Enum<VerticalPin>(), VerticalPin.Top, showInInspector: false);
    internal static readonly ModelField<double> LeftField = new("left", "左", FiniteCoord, 0.0, showInInspector: false);
    internal static readonly ModelField<double> RightField = new("right", "右", FiniteCoord, 0.0, showInInspector: false);
    internal static readonly ModelField<double> OffsetXField = new("offsetX", "水平偏移", FiniteCoord, 0.0, showInInspector: false);
    internal static readonly ModelField<double> RelativeXField = new("relativeX", "水平比例", Properties.Ratio, 0.5, showInInspector: false);
    internal static readonly ModelField<double?> WidthField = new("width", "宽度", DimensionType, null, showInInspector: false);
    internal static readonly ModelField<double> TopField = new("top", "上", FiniteCoord, 0.0, showInInspector: false);
    internal static readonly ModelField<double> BottomField = new("bottom", "下", FiniteCoord, 0.0, showInInspector: false);
    internal static readonly ModelField<double> OffsetYField = new("offsetY", "垂直偏移", FiniteCoord, 0.0, showInInspector: false);
    internal static readonly ModelField<double> RelativeYField = new("relativeY", "垂直比例", Properties.Ratio, 0.5, showInInspector: false);
    internal static readonly ModelField<double?> HeightField = new("height", "高度", DimensionType, null, showInInspector: false);

    [ObservableProperty] public partial HorizontalPin HorizontalPin { get; set; } = HorizontalPin.Left;
    [ObservableProperty] public partial VerticalPin VerticalPin { get; set; } = VerticalPin.Top;
    // Fractions of the available travel (parent extent minus item extent). Both
    // ends stay flush to the corresponding edge even when the item auto-sizes.
    [ObservableProperty] public partial double RelativeX { get; set; } = .5;
    [ObservableProperty] public partial double RelativeY { get; set; } = .5;
    [ObservableProperty] public partial double Left { get; set; }
    [ObservableProperty] public partial double Right { get; set; }
    [ObservableProperty] public partial double OffsetX { get; set; }
    [ObservableProperty] public partial double Top { get; set; }
    [ObservableProperty] public partial double Bottom { get; set; }
    [ObservableProperty] public partial double OffsetY { get; set; }
    [ObservableProperty] public partial double? Width { get; set; }
    [ObservableProperty] public partial double? Height { get; set; }

    public bool IsFill => HorizontalPin == HorizontalPin.Stretch && VerticalPin == VerticalPin.Stretch;

    public void SetFill(double margin = 0) {
        HorizontalPin = HorizontalPin.Stretch;
        VerticalPin = VerticalPin.Stretch;
        Left = margin;
        Right = margin;
        Top = margin;
        Bottom = margin;
        Width = null;
        Height = null;
    }

    internal FreeSlot Slot {
        get => new(HorizontalPin, VerticalPin, RelativeX, RelativeY, Left, Right, OffsetX, Top, Bottom, OffsetY, Width, Height);
        set {
            HorizontalPin = value.HorizontalPin;
            VerticalPin = value.VerticalPin;
            RelativeX = value.RelativeX;
            RelativeY = value.RelativeY;
            Left = value.Left;
            Right = value.Right;
            OffsetX = value.OffsetX;
            Top = value.Top;
            Bottom = value.Bottom;
            OffsetY = value.OffsetY;
            Width = value.Width;
            Height = value.Height;
        }
    }

    public Rect ResolveRect(Size containerSize, Size desiredSize) {
        double width = HorizontalPin == HorizontalPin.Stretch
            ? Math.Max(MinDimension, containerSize.Width - Left - Right)
            : (Width ?? desiredSize.Width);
        double x = HorizontalPin switch {
            HorizontalPin.Left or HorizontalPin.Stretch => Left,
            HorizontalPin.Relative => (containerSize.Width - width) * RelativeX,
            HorizontalPin.Right => containerSize.Width - Right - width,
            HorizontalPin.Center => (containerSize.Width - width) / 2 + OffsetX,
            _ => Left
        };

        double height = VerticalPin == VerticalPin.Stretch
            ? Math.Max(MinDimension, containerSize.Height - Top - Bottom)
            : (Height ?? desiredSize.Height);
        double y = VerticalPin switch {
            VerticalPin.Top or VerticalPin.Stretch => Top,
            VerticalPin.Relative => (containerSize.Height - height) * RelativeY,
            VerticalPin.Bottom => containerSize.Height - Bottom - height,
            VerticalPin.Center => (containerSize.Height - height) / 2 + OffsetY,
            _ => Top
        };

        return new Rect(x, y, width, height);
    }

    internal static double Fraction(double origin, double travel, double fallback) =>
        Math.Abs(travel) < 1e-7 ? fallback : Math.Clamp(origin / travel, 0, 1);

    // Legacy DIP pins need no geometry. A relative pin needs the current slot
    // and parent extents; zero travel keeps its ratio for the next resize.
    public void ApplyDelta(Vector delta) => ApplyDelta(delta, default, default);

    public void ApplyDelta(Vector delta, Size container, Size item) {
        switch (HorizontalPin) {
            case HorizontalPin.Left:
                Left += delta.X;
                break;
            case HorizontalPin.Right:
                Right -= delta.X;
                break;
            case HorizontalPin.Relative:
                if (delta.X != 0) {
                    var travel = container.Width - item.Width;
                    RelativeX = Fraction(travel * RelativeX + delta.X, travel, RelativeX);
                }
                break;
            case HorizontalPin.Center:
                OffsetX += delta.X;
                break;
            case HorizontalPin.Stretch:
                Left += delta.X;
                Right -= delta.X;
                break;
        }

        switch (VerticalPin) {
            case VerticalPin.Top:
                Top += delta.Y;
                break;
            case VerticalPin.Bottom:
                Bottom -= delta.Y;
                break;
            case VerticalPin.Relative:
                if (delta.Y != 0) {
                    var travel = container.Height - item.Height;
                    RelativeY = Fraction(travel * RelativeY + delta.Y, travel, RelativeY);
                }
                break;
            case VerticalPin.Center:
                OffsetY += delta.Y;
                break;
            case VerticalPin.Stretch:
                Top += delta.Y;
                Bottom -= delta.Y;
                break;
        }
    }

    public void ApplyRect(Rect rect, Size containerSize, bool updateHorizontal, bool updateVertical, bool pinWidth, bool pinHeight) {
        if (updateHorizontal) {
            switch (HorizontalPin) {
                case HorizontalPin.Left:
                    Left = rect.Left;
                    if (pinWidth)
                        Width = Math.Clamp(rect.Width, MinDimension, MaxDimension);
                    break;
                case HorizontalPin.Right:
                    Right = containerSize.Width - rect.Right;
                    if (pinWidth)
                        Width = Math.Clamp(rect.Width, MinDimension, MaxDimension);
                    break;
                case HorizontalPin.Relative:
                    RelativeX = Fraction(rect.Left, containerSize.Width - rect.Width, RelativeX);
                    if (pinWidth)
                        Width = Math.Clamp(rect.Width, MinDimension, MaxDimension);
                    break;
                case HorizontalPin.Center:
                    OffsetX = (rect.Left + rect.Width / 2) - containerSize.Width / 2;
                    if (pinWidth)
                        Width = Math.Clamp(rect.Width, MinDimension, MaxDimension);
                    break;
                case HorizontalPin.Stretch:
                    Left = rect.Left;
                    Right = containerSize.Width - rect.Right;
                    break;
            }
        }

        if (updateVertical) {
            switch (VerticalPin) {
                case VerticalPin.Top:
                    Top = rect.Top;
                    if (pinHeight)
                        Height = Math.Clamp(rect.Height, MinDimension, MaxDimension);
                    break;
                case VerticalPin.Bottom:
                    Bottom = containerSize.Height - rect.Bottom;
                    if (pinHeight)
                        Height = Math.Clamp(rect.Height, MinDimension, MaxDimension);
                    break;
                case VerticalPin.Relative:
                    RelativeY = Fraction(rect.Top, containerSize.Height - rect.Height, RelativeY);
                    if (pinHeight)
                        Height = Math.Clamp(rect.Height, MinDimension, MaxDimension);
                    break;
                case VerticalPin.Center:
                    OffsetY = (rect.Top + rect.Height / 2) - containerSize.Height / 2;
                    if (pinHeight)
                        Height = Math.Clamp(rect.Height, MinDimension, MaxDimension);
                    break;
                case VerticalPin.Stretch:
                    Top = rect.Top;
                    Bottom = containerSize.Height - rect.Bottom;
                    break;
            }
        }
    }

    public void ConvertHorizontalPin(HorizontalPin next, double containerWidth, double currentX, double currentWidth) {
        if (HorizontalPin == next)
            return;
        if (HorizontalPin == HorizontalPin.Stretch && next != HorizontalPin.Stretch)
            Width = Math.Clamp(currentWidth, MinDimension, MaxDimension);
        HorizontalPin = next;
        switch (next) {
            case HorizontalPin.Left:
                Left = currentX;
                break;
            case HorizontalPin.Right:
                Right = containerWidth - (currentX + currentWidth);
                break;
            case HorizontalPin.Relative:
                RelativeX = Fraction(currentX, containerWidth - currentWidth, .5);
                break;
            case HorizontalPin.Center:
                OffsetX = (currentX + currentWidth / 2) - containerWidth / 2;
                break;
            case HorizontalPin.Stretch:
                Left = currentX;
                Right = containerWidth - (currentX + currentWidth);
                Width = null;
                break;
        }
    }

    public void ConvertVerticalPin(VerticalPin next, double containerHeight, double currentY, double currentHeight) {
        if (VerticalPin == next)
            return;
        if (VerticalPin == VerticalPin.Stretch && next != VerticalPin.Stretch)
            Height = Math.Clamp(currentHeight, MinDimension, MaxDimension);
        VerticalPin = next;
        switch (next) {
            case VerticalPin.Top:
                Top = currentY;
                break;
            case VerticalPin.Bottom:
                Bottom = containerHeight - (currentY + currentHeight);
                break;
            case VerticalPin.Relative:
                RelativeY = Fraction(currentY, containerHeight - currentHeight, .5);
                break;
            case VerticalPin.Center:
                OffsetY = (currentY + currentHeight / 2) - containerHeight / 2;
                break;
            case VerticalPin.Stretch:
                Top = currentY;
                Bottom = containerHeight - (currentY + currentHeight);
                Height = null;
                break;
        }
    }
}

internal readonly record struct FreeSlot(
    HorizontalPin HorizontalPin,
    VerticalPin VerticalPin,
    double RelativeX,
    double RelativeY,
    double Left,
    double Right,
    double OffsetX,
    double Top,
    double Bottom,
    double OffsetY,
    double? Width,
    double? Height);
