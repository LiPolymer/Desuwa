namespace Desuwa.Coup;

public readonly record struct UnderlayPointerSample(PixelPoint ScreenPosition, int WheelDelta)
{
    public bool HasExited { get; init; }
}
