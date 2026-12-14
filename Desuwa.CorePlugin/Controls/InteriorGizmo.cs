using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Controls;

// Small interior controls leave free-layout edge and corner handles available.
internal abstract class InteriorGizmo<TElement, TView>(int gripCount) : Canvas, IGizmo<TElement>
    where TElement : Element where TView : Control, IElementView<TElement> {
    const double Hit = 22;
    readonly Border[] _grips = new Border[gripCount];
    readonly Point[] _centers = new Point[gripCount];
    readonly Cursor _cursor = new(StandardCursorType.Hand);
    protected TElement Model { get; private set; } = null!;
    protected TView View { get; private set; } = null!;
    protected GizmoContext Context { get; private set; } = null!;
    protected GizmoReadout Readout { get; private set; } = null!;
    protected virtual Rect DrawingRect => new(View.Bounds.Size);

    public void Mount(TElement target, GizmoContext context) {
        if (context.Selection.Count != 1 || context.Target is not TView view)
            return;
        Model = target;
        View = view;
        Context = context;
        var accent = context.Host.TryFindResource("AccentFillColorDefaultBrush", out var resource) && resource is IBrush brush
            ? brush : Brushes.DodgerBlue;
        for (int i = 0; i < _grips.Length; i++) {
            var dot = new Border {
                Width = 12, Height = 12, CornerRadius = new CornerRadius(i == 0 ? 6 : 2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Background = accent, BorderThickness = new Thickness(2), BorderBrush = Brushes.White,
                BoxShadow = new BoxShadows(new BoxShadow { Color = Color.FromArgb(110, 0, 0, 0), Blur = 4, OffsetY = 1 })
            };
            _grips[i] = new Border { Width = Hit, Height = Hit, Background = Brushes.Transparent, Cursor = _cursor, Child = dot };
            Children.Add(_grips[i]);
        }
        Readout = new GizmoReadout(context, accent);
        Children.Add(Readout);
        context.Visual = this;
        context.BeginGesture = Begin;
        context.GeometryChanged += Refresh;
        target.PropertyChanged += OnChanged;
        Refresh();
    }

    public void Unmount() {
        if (Context != null) {
            Model.PropertyChanged -= OnChanged;
            Context.GeometryChanged -= Refresh;
            Context.BeginGesture = null;
            Context.Visual = null;
            ClearPreview();
            foreach (var grip in _grips)
                grip.Cursor = null;
        }
        _cursor.Dispose();
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    protected void Refresh() {
        Width = Context.OverlaySize.Width;
        Height = Context.OverlaySize.Height;
        var rect = DrawingRect;
        var transform = Context.LocalToOverlay;
        foreach (var grip in _grips)
            grip.IsVisible = false;
        if (rect.Width <= 0 || rect.Height <= 0 || !transform.TryInvert(out _) ||
            new Vector(transform.M11, transform.M12).Length * rect.Width < 72 ||
            new Vector(transform.M21, transform.M22).Length * rect.Height < 72)
            return;

        PlaceGrips(rect);
    }

    protected abstract void PlaceGrips(Rect rect);
    protected abstract void ClearPreview();
    protected abstract IGizmoGesture BeginDrag(int index, Point origin, Matrix inverse);

    protected void Position(int index, Point local, string tip) {
        var center = Context.ToOverlay(local);
        if (index > 0 && Point.Distance(center, _centers[0]) < Hit) {
            // Keep coincident endpoints independently selectable.
            Vector inward = Context.ToOverlay(DrawingRect.Center) - center;
            if (inward.Length > 0)
                center += inward * (Hit / inward.Length);
        }
        _centers[index] = center;
        var grip = _grips[index];
        grip.IsVisible = true;
        SetLeft(grip, center.X - Hit / 2);
        SetTop(grip, center.Y - Hit / 2);
        if (!Equals(ToolTip.GetTip(grip), tip)) {
            ToolTip.SetTip(grip, tip);
            AutomationProperties.SetName(grip, tip);
        }
    }

    IGizmoGesture? Begin(GizmoPointer pointer) {
        if (!Context.LocalToOverlay.TryInvert(out var inverse))
            return null;
        for (int i = _grips.Length - 1; i >= 0; i--) {
            if (_grips[i].IsVisible && _grips[i].Bounds.Width > 0 &&
                new Rect(_centers[i] - new Vector(Hit / 2, Hit / 2), new Size(Hit, Hit)).Contains(pointer.Position))
                return BeginDrag(i, pointer.Position, inverse);
        }
        return null;
    }
}
