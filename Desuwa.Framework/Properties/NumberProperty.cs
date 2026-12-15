using System.Collections.Immutable;

namespace Desuwa.Framework.Properties;

public readonly record struct DayKey(PropertyFrame Time, double Value);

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
    public bool IsBound => !Keys.IsEmpty;

    internal double Checked(double value) => value >= Minimum && value <= Maximum
        ? value : throw new ArgumentOutOfRangeException(Key, value, $"Expected {Minimum} to {Maximum}.");

    // The first key follows the last across midnight; 24:00 isn't a second copy of 00:00.
    internal double Evaluate(PropertyFrame time) {
        if (!IsBound)
            return Literal;
        if (Keys.Length == 1)
            return Keys[0].Value;
        int index = Find(time);
        if (index >= 0)
            return Keys[index].Value;

        int next = ~index;
        var a = Keys[next == 0 ? Keys.Length - 1 : next - 1];
        var b = Keys[next == Keys.Length ? 0 : next];
        int start = a.Time.Minute - (next == 0 ? PropertyFrame.MinutesPerDay : 0);
        int end = b.Time.Minute + (next == Keys.Length ? PropertyFrame.MinutesPerDay : 0);
        // The two rounded products in Lerp can land just below 0.1 even
        // between identical 0.1 keys. A sample must itself be recordable.
        double value = double.Lerp(a.Value, b.Value, (double)(time.Minute - start) / (end - start));
        return Math.Clamp(value, Math.Min(a.Value, b.Value), Math.Max(a.Value, b.Value));
    }

    int Find(PropertyFrame time) => Keys.AsSpan().BinarySearch(new Search(time.Minute));
    readonly record struct Search(int Minute) : IComparable<DayKey> {
        public int CompareTo(DayKey key) => Minute.CompareTo(key.Time.Minute);
    }

    public bool HasKey(PropertyFrame time) => Find(time) >= 0;

    // Both a canvas gesture and a field edit use this path. Binding never destroys the literal.
    public void Edit(PropertyFrame time, double value) {
        if (!IsBound)
            Replace(Checked(value), []);
        else if (value != time[this])
            SetKey(time, value);
    }

    public void SetKey(PropertyFrame time, double value) {
        var key = new DayKey(time, Checked(value));
        int index = Find(time);
        if (index < 0)
            Replace(Literal, Keys.Insert(~index, key));
        else if (Keys[index] != key)
            Replace(Literal, Keys.SetItem(index, key));
    }

    public void RemoveKey(PropertyFrame time) => Replace(Literal, Keys.RemoveAt(Find(time)));
    public void Unbind() => Replace(Literal, []);
    public override void Reset() => Replace(_initial, []);

    internal void Replace(double literal, ImmutableArray<DayKey> keys) {
        if (Literal == literal && Keys == keys)
            return;
        Literal = literal;
        Keys = keys;
        Changed(Key);
    }
}
