using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Driving;

/// <summary>Zero-reflection, zero-boxing hot-path driver value accessors.</summary>
public static class ModelFieldValues {
    public static T Get<T>(this IDriverValues values, ModelField<T> field) {
        var model = values.Model ?? throw new InvalidOperationException($"Driver values have no attached model for '{field.Id}'.");
        return values.Get(field, field.Read(model));
    }

    public static T Get<T>(this IDriverValues values, ModelField<T> field, T baseValue) {
        if (!field.Drivable || !values.HasDrivers)
            return baseValue;
        if (typeof(T) == typeof(double)) {
            double r = values.GetNumber(field.Id, Unsafe.As<T, double>(ref baseValue));
            return Unsafe.As<double, T>(ref r);
        }
        if (typeof(T) == typeof(Vector)) {
            var r = values.GetVector(field.Id, Unsafe.As<T, Vector>(ref baseValue));
            return Unsafe.As<Vector, T>(ref r);
        }
        if (typeof(T) == typeof(bool)) {
            bool r = values.GetBool(field.Id, Unsafe.As<T, bool>(ref baseValue));
            return Unsafe.As<bool, T>(ref r);
        }
        if (typeof(T) == typeof(Color)) {
            var r = values.GetColor(field.Id, Unsafe.As<T, Color>(ref baseValue));
            return Unsafe.As<Color, T>(ref r);
        }
        if (typeof(T) == typeof(string)) {
            var r = values.GetString(field.Id, Unsafe.As<T, string>(ref baseValue));
            return Unsafe.As<string, T>(ref r);
        }
        if (typeof(T) == typeof(int)) {
            double r = values.GetNumber(field.Id, Unsafe.As<T, int>(ref baseValue));
            int i = (int)Math.Round(r);
            return Unsafe.As<int, T>(ref i);
        }
        if (typeof(T) == typeof(Point)) {
            var p = Unsafe.As<T, Point>(ref baseValue);
            var v = values.GetVector(field.Id, new Vector(p.X, p.Y));
            var r = new Point(v.X, v.Y);
            return Unsafe.As<Point, T>(ref r);
        }
        if (field.TypedType.Signal is { } signal) {
            var basis = signal.ToSignal(baseValue);
            var driven = signal.Kind switch {
                DriverValueKind.Number => DriverValue.FromNumber(values.GetNumber(field.Id, basis.AsNumber())),
                DriverValueKind.Vector2 => DriverValue.FromVector(values.GetVector(field.Id, basis.AsVector())),
                DriverValueKind.Bool => DriverValue.FromBool(values.GetBool(field.Id, basis.AsBool())),
                DriverValueKind.Color => DriverValue.FromColor(values.GetColor(field.Id, basis.AsColor())),
                DriverValueKind.Resource => values.GetResource(field.Id, basis),
                _ => DriverValue.FromString(values.GetString(field.Id, basis.AsString()))
            };
            return signal.FromSignal(driven);
        }
        return baseValue;
    }
}
