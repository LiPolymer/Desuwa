using System.Collections.Immutable;
using Desuwa.Framework.Expressions;

namespace Desuwa.Framework.Properties;

// Only display frames carry this editor overlay. Persisted keys always use plain time.
internal sealed record DayDraft(NumberProperty Field, ImmutableArray<DayKey> Keys);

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

    internal DayDraft? Draft { get; init; }
    internal SceneExpressions? Expressions { get; init; }
    public double this[NumberProperty property] {
        get {
            if (property.Expression is { } expression)
                return Math.Clamp(Expressions?.ReadNumber(expression, property.Literal) ?? property.Literal,
                    property.Minimum, property.Maximum);
            return Draft is { } d && d.Field == property ? NumberProperty.Sample(d.Keys, Minute) : property.Evaluate(this);
        }
    }
    public bool this[ToggleProperty property] => property.Value;

    public override string ToString() => $"{Minute / 60:00}:{Minute % 60:00}";
}
