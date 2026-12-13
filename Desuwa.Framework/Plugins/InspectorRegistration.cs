using Avalonia.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.Framework.Plugins;

public sealed class InspectorRegistration {
    readonly Func<IReadOnlyList<object>, InspectorContext, InspectorMount> _mount;
    public string? Title { get; }

    internal InspectorRegistration(string? title, Func<IReadOnlyList<object>, InspectorContext, InspectorMount> mount) {
        Title = title;
        _mount = mount;
    }

    public InspectorMount Mount(IReadOnlyList<object> targets, InspectorContext context) => _mount(targets, context);
}

public sealed class InspectorMount : IDisposable {
    Action? _unmount;
    public Control View { get; }

    InspectorMount(Control view) => View = view;

    internal static InspectorMount Create<T, TControl>(T target, InspectorContext context) where TControl : Control, new() {
        var view = new TControl { DataContext = target };
        var mount = new InspectorMount(view);
        if (view is IInspector<T> inspector) {
            mount._unmount = inspector.Unmount;
            try {
                inspector.Mount(target, context);
            } catch {
                mount.Dispose();
                throw;
            }
        }
        return mount;
    }

    public void Dispose() => Interlocked.Exchange(ref _unmount, null)?.Invoke();
}
