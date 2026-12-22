using Avalonia.Controls;
using Desuwa.Framework.Modifiers;

namespace Desuwa.Framework.Runtime;

internal abstract class ModifierMount(ModifierContext context) : IDisposable {
    internal ModifierContext Context { get; } = context;
    internal Decorator? Wrapper => Context.Wrapper;
    internal Decorator? Input => Wrapper is FilterLayer filter ? filter.Input : Wrapper;
    internal abstract object Runtime { get; }
    internal abstract void Update();
    protected abstract void Unmount();

    internal static ModifierMount Create<T, TRuntime>(Modifier model, ModifierContext context)
        where T : Modifier where TRuntime : class, IModifierRuntime<T>, new() {
        var runtime = new TRuntime();
        var mount = new TypedMount<T>((T)model, context, runtime);
        try {
            context.Model = model;
            context.DriverSlots = context.Element.Surface.Session.Registry[model.GetType()].GetDriverSlotMap();
            var wrapper = runtime.Mount((T)model, context);
            var input = wrapper is FilterLayer filter ? filter.Input : wrapper;
            if (wrapper != null && (input!.Child != null || wrapper.Parent != null || wrapper == context.Target))
                throw new InvalidOperationException("A modifier must return its own empty wrapper.");
            context.Wrapper = wrapper;
            context.FinalizeDriverBindings();
            mount.Update();
            return mount;
        } catch {
            mount.Dispose();
            throw;
        }
    }

    public void Dispose() {
        if (Input is { } input)
            input.Child = null;
        try {
            Context.End();
        } finally {
            Unmount();
        }
    }

    sealed class TypedMount<T>(T model, ModifierContext context, IModifierRuntime<T> runtime) : ModifierMount(context)
        where T : Modifier {
        internal override object Runtime => runtime;
        internal override void Update() => runtime.Update(model);
        protected override void Unmount() => runtime.Unmount();
    }
}
