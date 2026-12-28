using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Runtime;

namespace Desuwa.Framework.Editing;

/// <summary>Partition a form or group at mount time, keeping the two halves of mixed rows aligned.</summary>
internal sealed class InspectorLayout(bool row = false) {
    static readonly StreamGeometry Chevron = StreamGeometry.Parse("M1 0 L6 5 L1 10 L0 9 L4 5 L0 1 Z");
    Panel? _normal;
    Panel? _advanced;

    internal void Add(Control control) => Add(control, control is FieldHost { IsAdvanced: true });

    void Add(Control control, bool advanced) {
        ref var panel = ref (advanced ? ref _advanced : ref _normal);
        panel ??= row ? new Grid { ColumnSpacing = 8 } : new StackPanel { Spacing = 6 };
        panel.Children.Add(control);
    }

    internal void AddRow(InspectorLayout cells) {
        if (cells._normal is Grid normal) Add(Arrange(normal), false);
        if (cells._advanced is Grid advanced) Add(Arrange(advanced), true);
    }

    static Grid Arrange(Grid grid) {
        void Reflow() {
            int column = 0;
            foreach (var child in grid.Children) {
                if (!child.IsVisible) continue;
                if (column == grid.ColumnDefinitions.Count)
                    grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                Grid.SetColumn(child, column++);
            }
            while (grid.ColumnDefinitions.Count > column)
                grid.ColumnDefinitions.RemoveAt(grid.ColumnDefinitions.Count - 1);
            grid.IsVisible = column != 0;
        }
        WatchVisibility(grid, Reflow);
        return grid;
    }

    internal static void WatchVisibility(Panel panel, Action update) {
        void Changed(object? sender, AvaloniaPropertyChangedEventArgs args) {
            if (args.Property == Visual.IsVisibleProperty) update();
        }
        foreach (var child in panel.Children) child.PropertyChanged += Changed;
        update();
    }

    internal StackPanel Build(InspectorContext context, List<IDisposable> disposables) {
        var panel = (StackPanel?)_normal ?? new StackPanel { Spacing = 6 };
        if (_advanced is not { } content) return panel;
        var rotation = new RotateTransform();
        var arrow = new PathIcon { Data = Chevron, Width = 12, Height = 10, RenderTransform = rotation };
        var header = new Button {
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent, BorderThickness = default, Padding = new Thickness(0), MinHeight = 28,
            Content = new StackPanel {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { arrow, new TextBlock { Text = "高级设置", FontWeight = FontWeight.SemiBold } }
            }
        };
        void Expand(bool expanded) {
            content.IsVisible = expanded;
            rotation.Angle = expanded ? 90 : 0;
            AutomationProperties.SetName(header, expanded ? "折叠高级设置" : "展开高级设置");
        }
        header.Click += (_, _) => Expand(!content.IsVisible);
        var section = new StackPanel { Spacing = panel.Spacing, Children = { header, content } };
        WatchVisibility(content, () => section.IsVisible = content.Children.Any(static c => c.IsVisible));
        panel.Children.Add(section);
        var settings = context.Services.Get<IExperienceSettings>();
        Expand(settings?.PowerMode == true);
        if (settings != null)
            disposables.Add(new PowerModeBinding(settings, Expand, context.Lifetime));
        return panel;
    }

    sealed class PowerModeBinding : IDisposable {
        IExperienceSettings? _settings;
        readonly Action<bool> _expand;
        readonly CancellationTokenRegistration _registration;

        internal PowerModeBinding(IExperienceSettings settings, Action<bool> expand, CancellationToken lifetime) {
            _settings = settings;
            _expand = expand;
            settings.PropertyChanged += Changed;
            _registration = lifetime.Register(Unsubscribe);
        }

        void Changed(object? sender, PropertyChangedEventArgs args) {
            if (_settings is { } settings && args.PropertyName is null or "" or nameof(IExperienceSettings.PowerMode))
                _expand(settings.PowerMode);
        }

        void Unsubscribe() {
            if (Interlocked.Exchange(ref _settings, null) is { } settings)
                settings.PropertyChanged -= Changed;
        }

        public void Dispose() {
            _registration.Dispose();
            Unsubscribe();
        }
    }
}
