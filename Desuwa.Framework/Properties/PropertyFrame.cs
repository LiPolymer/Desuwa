namespace Desuwa.Framework.Properties;

// A single sample for an entire edit or draw. A frame never owns or mutates scene data.
public readonly record struct PropertyFrame {
    internal const int MinutesPerDay = 24 * 60;
    public int Minute { get; }
    public double DayProgress => (double)Minute / MinutesPerDay;

    public PropertyFrame(int minute) {
        ArgumentOutOfRangeException.ThrowIfNegative(minute);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(minute, MinutesPerDay);
        Minute = minute;
    }

    public double this[NumberProperty property] => property.Evaluate(this);
    public bool this[ToggleProperty property] => property.Value;

    public override string ToString() => $"{Minute / 60:00}:{Minute % 60:00}";
}
