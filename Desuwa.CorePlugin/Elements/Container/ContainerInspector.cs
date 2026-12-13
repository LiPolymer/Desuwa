using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Container;

public sealed class ContainerInspector : UserControl, IInspector<ContainerElement> {
    static readonly ContainerOverflow[] Modes = [
        ContainerOverflow.Clip,
        ContainerOverflow.Scroll,
        ContainerOverflow.Visible
    ];
    static readonly string[] ModeLabels = [
        "裁剪（不显示滚动条）",
        "自动滚动",
        "允许溢出（不裁剪）"
    ];

    readonly ComboBox _overflow = new() {
        HorizontalAlignment = HorizontalAlignment.Stretch,
        ItemsSource = ModeLabels
    };
    ContainerElement? _target;
    bool _refreshing;

    public ContainerInspector() {
        AutomationProperties.SetName(_overflow, "溢出方式");
        _overflow.SelectionChanged += (_, _) => {
            if (_refreshing || _target == null || _overflow.SelectedIndex < 0)
                return;
            _target.Overflow = Modes[_overflow.SelectedIndex];
        };
        Content = new StackPanel {
            Spacing = 8,
            Children = {
                new StackPanel {
                    Spacing = 4,
                    Children = {
                        new TextBlock { Text = "溢出方式" },
                        _overflow
                    }
                },
                new TextBlock {
                    Text = "裁剪适合壁纸根容器与卡片；自动滚动支持内容超出时滚动；允许溢出可完整显示外发光与阴影。",
                    FontSize = 12,
                    Opacity = 0.75,
                    TextWrapping = Avalonia.Media.TextWrapping.Wrap
                }
            }
        };
    }

    public void Mount(ContainerElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target != null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) {
        if (_target != null && e.PropertyName == nameof(ContainerElement.Overflow))
            Refresh(_target);
    }

    void Refresh(ContainerElement target) {
        _refreshing = true;
        try {
            var effective = target.ResolveOverflow(target.Parent == null);
            _overflow.SelectedIndex = Array.IndexOf(Modes, effective);
        } finally {
            _refreshing = false;
        }
    }
}
