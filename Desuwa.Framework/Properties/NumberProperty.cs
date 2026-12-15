using System.Collections.Immutable;
using Desuwa.Framework.Expressions;

namespace Desuwa.Framework.Properties;

// Smooth describes the segment leaving this key, including the wrap across midnight.
public readonly record struct DayKey(PropertyFrame Time, double Value, bool Smooth = false);

public sealed class NumberProperty : PropertyField {
    readonly double _initial;

    internal NumberProperty(string key, string label, double minimum, double maximum, double initial,
        string unit, double step, bool slider, double displayScale, Action<string> changed) : base(key, label, changed) {
        Minimum = minimum;
        Maximum = maximum;
        Unit = unit;
        Step = step;
        Slider = slider;
        DisplayScale = displayScale;
        _initial = Literal = Checked(initial);
    }

    public double Minimum { get; }
    public double Maximum { get; }
    public string Unit { get; }
    public double Step { get; }
    public bool Slider { get; }
    public double DisplayScale { get; }
    public double Literal { get; private set; }
    public ImmutableArray<DayKey> Keys { get; private set; } = [];
    public ExpressionNode? Expression { get; private set; }
    public bool IsBound => !Keys.IsEmpty || Expression != null;

    internal double Checked(double value) => value >= Minimum && value <= Maximum
        ? value : throw new ArgumentOutOfRangeException(Key, value, $"Expected {Minimum} to {Maximum}.");

    // The first key follows the last across midnight; 24:00 isn't a second copy of 00:00.
    internal double Evaluate(PropertyFrame time) => Keys.IsEmpty ? Literal : Sample(Keys, time.Minute);

    internal static double Sample(ImmutableArray<DayKey> keys, int minute) {
        if (keys.Length == 1)
            return keys[0].Value;
        int index = keys.AsSpan().BinarySearch(new Search(minute));
        if (index >= 0)
            return keys[index].Value;

        int next = ~index;
        var a = keys[next == 0 ? keys.Length - 1 : next - 1];
        var b = keys[next == keys.Length ? 0 : next];
        int start = a.Time.Minute - (next == 0 ? PropertyFrame.MinutesPerDay : 0);
        int end = b.Time.Minute + (next == keys.Length ? PropertyFrame.MinutesPerDay : 0);
        double t = (double)(minute - start) / (end - start);
        if (a.Smooth)
            t = t * t * (3 - 2 * t);

        // Lerp can round outside the endpoints. Every sample must be recordable.
        return Math.Clamp(double.Lerp(a.Value, b.Value, t), Math.Min(a.Value, b.Value), Math.Max(a.Value, b.Value));
    }

    internal static int SegmentAt(ImmutableArray<DayKey> keys, PropertyFrame time) {
        int index = keys.AsSpan().BinarySearch(new Search(time.Minute));
        return SegmentStart(index, keys.Length);
    }

    static int SegmentStart(int index, int count) {
        if (index >= 0)
            return index;
        int next = ~index;
        return next == 0 ? count - 1 : next - 1;
    }

    int Find(PropertyFrame time) => Keys.AsSpan().BinarySearch(new Search(time.Minute));
    readonly record struct Search(int Minute) : IComparable<DayKey> {
        public int CompareTo(DayKey key) => Minute.CompareTo(key.Time.Minute);
    }

    public bool HasKey(PropertyFrame time) => Find(time) >= 0;

    // Both a canvas gesture and a field edit use this path. Binding never destroys the literal.
    public void Edit(PropertyFrame time, double value) {
        if (Expression != null)
            return; // A driven field has no writable value or key at this time.
        if (Keys.IsEmpty)
            Replace(Checked(value), []);
        else if (value != time[this])
            SetKey(time, value);
    }

    public void SetKey(PropertyFrame time, double value, bool? smooth = null) {
        int index = Find(time);
        bool ease = smooth ?? (!Keys.IsEmpty && Keys[SegmentStart(index, Keys.Length)].Smooth);
        var key = new DayKey(new PropertyFrame(time.Minute), Checked(value), ease);
        if (index < 0)
            Replace(Literal, Keys.Insert(~index, key));
        else if (Keys[index] != key)
            Replace(Literal, Keys.SetItem(index, key));
    }

    public void RemoveKey(PropertyFrame time) => Replace(Literal, Keys.RemoveAt(Find(time)));
    public void Bind(ExpressionNode expression) {
        if (expression.Type != ExpressionType.Number)
            throw new ArgumentException("A number field needs a numeric expression.", nameof(expression));
        Replace(Literal, [], expression);
    }

    public void Unbind() => Replace(Literal, []);
    public override void Reset() => Replace(_initial, []);

    internal void Replace(double literal, ImmutableArray<DayKey> keys, ExpressionNode? expression = null) {
        if (Literal == literal && Keys == keys && Expression == expression)
            return;
        Literal = literal;
        Keys = keys;
        Expression = expression;
        Changed(Key);
    }
}
