namespace Desuwa.Framework.Editing;

// Basic controls can bind DataContext directly. Multi-editors use IReadOnlyList<T> as TTarget.
public interface IInspector<in TTarget> {
    void Mount(TTarget target, InspectorContext context);
    void Unmount();
}
