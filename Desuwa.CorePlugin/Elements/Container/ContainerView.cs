using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Grid;
using Desuwa.CorePlugin.Arrangements.Stack;
using Desuwa.Framework.Arrangements;
using Desuwa.Framework.Runtime;

namespace Desuwa.CorePlugin.Elements.Container;

internal sealed class ContainerView : ScrollViewer {
    static readonly Size EmptyPlaceholderSize = new(240, 160);

    readonly ContainerElement _model;
    readonly ElementContext _context;
    ScrollContentPresenter? _presenter;
    Arrangement? _arrangement;

    internal Size MeasuringConstraint { get; private set; } = new(double.PositiveInfinity, double.PositiveInfinity);

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    ContainerView(ContainerElement model, ElementContext context, ArrangementHost content) {
        _model = model;
        _context = context;
        Content = content;
        Background = Brushes.Transparent;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;

        model.PropertyChanged += OnModelChanged;
        HookArrangement(model.Arrangement);
        ApplyOverflowPolicy();
        context.Lifetime.Register(Detach);
    }

    internal static Control Create(ContainerElement model, ElementContext context) {
        var content = new ArrangementHost();
        // Keep child hosts mounted before the scroll template is applied, including
        // when the editor synchronously inserts a new nested container.
        content.SetValue(ElementHost.ContextProperty, context);
        return new ContainerView(model, context, content);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
        base.OnApplyTemplate(e);
        _presenter = e.NameScope.Find<ScrollContentPresenter>("PART_ContentPresenter");
        ApplyOverflowPolicy();
    }

    void Detach() {
        _model.PropertyChanged -= OnModelChanged;
        UnhookArrangement();
    }

    void HookArrangement(Arrangement? arrangement) {
        if (_arrangement == arrangement)
            return;
        UnhookArrangement();
        _arrangement = arrangement;
        if (_arrangement is StackArrangement or GridArrangement)
            _arrangement.PropertyChanged += OnArrangementChanged;
    }

    void UnhookArrangement() {
        if (_arrangement != null)
            _arrangement.PropertyChanged -= OnArrangementChanged;
        _arrangement = null;
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(ContainerElement.Arrangement)) {
            HookArrangement(_model.Arrangement);
            Offset = default;
            ApplyOverflowPolicy();
            InvalidateMeasure();
        } else if (e.PropertyName == nameof(ContainerElement.Overflow)) {
            ApplyOverflowPolicy();
            InvalidateMeasure();
        }
    }

    void OnArrangementChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName is nameof(StackArrangement.Orientation) or nameof(GridArrangement.ColumnSizing)) {
            ApplyOverflowPolicy();
            InvalidateMeasure();
        }
    }

    void ApplyOverflowPolicy() {
        var overflow = _model.ResolveOverflow(_context.Parent == null);
        bool clip = overflow != ContainerOverflow.Visible;
        ClipToBounds = clip;
        if (_presenter != null)
            _presenter.ClipToBounds = clip;

        if (overflow != ContainerOverflow.Scroll) {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Offset = default;
            return;
        }

        if (_model.Arrangement is StackArrangement stack) {
            HorizontalScrollBarVisibility = stack.Orientation == Orientation.Vertical
                ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
            VerticalScrollBarVisibility = stack.Orientation == Orientation.Horizontal
                ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        } else if (_model.Arrangement is GridArrangement { ColumnSizing: GridColumnSizing.EqualStretch }) {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        } else {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
    }

    protected override Size MeasureOverride(Size availableSize) {
        MeasuringConstraint = availableSize;
        var measured = base.MeasureOverride(availableSize);
        bool hasVisible = HasVisibleChildren();
        double width = !double.IsInfinity(availableSize.Width)
            ? availableSize.Width
            : (hasVisible ? measured.Width : EmptyPlaceholderSize.Width);
        double height = !double.IsInfinity(availableSize.Height)
            ? availableSize.Height
            : (hasVisible ? measured.Height : EmptyPlaceholderSize.Height);
        return new Size(width, height);
    }

    bool HasVisibleChildren() {
        foreach (var child in _model.Children) {
            if (child.IsEnabled)
                return true;
        }
        return false;
    }
}
