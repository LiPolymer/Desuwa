using Avalonia;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Runtime;

public interface IDriverBindingContext {
    /// <summary>The callback may run synchronously. Its argument is ready even before BindDrivers returns.</summary>
    IDriverValues BindDrivers(Action<IDriverValues> apply);
}

public static class DriverBindings {
    public static IDriverValues BindProperty<T>(this IDriverBindingContext context, ModelField<T> field, Func<T> getBase,
        AvaloniaObject target, AvaloniaProperty<T> property) =>
        context.BindDrivers(values => target.SetValue(property, values.Get(field, getBase())));

    public static IDriverValues BindProperty(this IDriverBindingContext context, string slotId, Func<double> getBase,
        AvaloniaObject target, AvaloniaProperty<double> property) =>
        context.BindDrivers(values => target.SetValue(property, values.GetNumber(slotId, getBase())));

    public static IDriverValues BindProperty(this IDriverBindingContext context, string slotId, Func<Vector> getBase,
        AvaloniaObject target, AvaloniaProperty<Vector> property) =>
        context.BindDrivers(values => target.SetValue(property, values.GetVector(slotId, getBase())));

    public static IDriverValues BindProperty(this IDriverBindingContext context, string slotId, Func<bool> getBase,
        AvaloniaObject target, AvaloniaProperty<bool> property) =>
        context.BindDrivers(values => target.SetValue(property, values.GetBool(slotId, getBase())));

    public static IDriverValues BindProperty(this IDriverBindingContext context, string slotId, Func<Color> getBase,
        AvaloniaObject target, AvaloniaProperty<Color> property) =>
        context.BindDrivers(values => target.SetValue(property, values.GetColor(slotId, getBase())));

    public static IDriverValues BindProperty(this IDriverBindingContext context, string slotId, Func<string> getBase,
        AvaloniaObject target, AvaloniaProperty<string> property) =>
        context.BindDrivers(values => target.SetValue(property, values.GetString(slotId, getBase())));
}
