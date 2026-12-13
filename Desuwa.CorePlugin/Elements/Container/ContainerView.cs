using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Container;

internal sealed class ContainerView : ScrollViewer, IArrangementViewport {
    static readonly Size EmptyPlaceholderSize = new(240, 160);

    readonly ContainerElement _model;
    readonly ArrangementHost _host;
    readonly bool _isRoot;
    ScrollContentPresenter? _presenter;
    Arrangement _arrangement;

    public Size MeasureConstraint { get; private set; } = new(double.PositiveInfinity, double.PositiveInfinity);
    public Size ViewportSize => Bounds.Size.Deflate(BorderThickness).Deflate(Padding);
    public bool CanScroll => _model.ResolveOverflow(_isRoot) == ContainerOverflow.Scroll;

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    internal ContainerView(ContainerElement model, ElementContext context) {
        _model = model;
        _isRoot = context.Parent == null;
        _host = new ArrangementHost { Viewport = this };
        // Mount children before the scroll template is applied, including synchronous editor inserts.
        _host.SetValue(ElementHost.ContextProperty, context);
        Content = _host;
        Background = Brushes.Transparent;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        model.PropertyChanged += OnModelChanged;
        _arrangement = model.Arrangement;
        _arrangement.PropertyChanged += OnArrangementChanged;
        ApplyOverflowPolicy();
        context.Lifetime.Register(Detach);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
        base.OnApplyTemplate(e);
        _presenter = e.NameScope.Find<ScrollContentPresenter>("PART_ContentPresenter");
        ApplyOverflowPolicy();
    }

    void Detach() {
        _model.PropertyChanged -= OnModelChanged;
        _arrangement.PropertyChanged -= OnArrangementChanged;
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(ContainerElement.Arrangement)) {
            _arrangement.PropertyChanged -= OnArrangementChanged;
            _arrangement = _model.Arrangement;
            _arrangement.PropertyChanged += OnArrangementChanged;
            Offset = default;
            ApplyOverflowPolicy();
            InvalidateMeasure();
        } else if (e.PropertyName == nameof(ContainerElement.Overflow)) {
            ApplyOverflowPolicy();
            InvalidateMeasure();
        }
    }

    void OnArrangementChanged(object? sender, PropertyChangedEventArgs e) {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Arrangement.ScrollAxes)) {
            ApplyOverflowPolicy();
            InvalidateMeasure();
        }
    }

    void ApplyOverflowPolicy() {
        var overflow = _model.ResolveOverflow(_isRoot);
        bool clip = overflow != ContainerOverflow.Visible;
        ClipToBounds = clip;
        if (_presenter != null)
            _presenter.ClipToBounds = clip;

        var axes = overflow == ContainerOverflow.Scroll ? _arrangement.ScrollAxes : ScrollAxes.None;
        HorizontalScrollBarVisibility = (axes & ScrollAxes.Horizontal) != 0
            ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        VerticalScrollBarVisibility = (axes & ScrollAxes.Vertical) != 0
            ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        if (axes == ScrollAxes.None)
            Offset = default;
    }

    protected override Size MeasureOverride(Size availableSize) {
        var constraint = availableSize.Deflate(BorderThickness).Deflate(Padding);
        if (MeasureConstraint != constraint) {
            MeasureConstraint = constraint;
            // ScrollViewer may keep offering infinity even when the viewport changes.
            if (CanScroll)
                _host.Child?.InvalidateMeasure();
        }
        var measured = base.MeasureOverride(availableSize);
        if (double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height))
            return availableSize;
        return Layouts.Viewport(availableSize, HasVisibleChildren() ? measured : EmptyPlaceholderSize);
    }

    bool HasVisibleChildren() {
        foreach (var child in _model.Children) {
            if (child.IsEnabled)
                return true;
        }
        return false;
    }
}
