using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.NowPlaying;

public sealed class NowPlayingInspector : UserControl, IInspector<NowPlayingElement> {
    static readonly NowPlayingLayout[] Layouts = [
        NowPlayingLayout.Card,
        NowPlayingLayout.Compact,
        NowPlayingLayout.Vinyl
    ];

    static readonly SegmentedOption[] LayoutOptions = [
        new("卡片布局", () => new FASymbolIcon { Symbol = FASymbol.DockLeft, FontSize = 15 }),
        new("紧凑条", () => new FAPathIcon {
            Data = Geometry.Parse("M1.5,6.5 A1.5,1.5 0 0 1 3,5 L13,5 A1.5,1.5 0 0 1 14.5,6.5 L14.5,9.5 A1.5,1.5 0 0 1 13,11 L3,11 A1.5,1.5 0 0 1 1.5,9.5 Z"),
            Width = 15, Height = 15, Stretch = Stretch.Uniform, IsHitTestVisible = false
        }),
        new("黑胶唱片", () => new FAPathIcon {
            Data = Geometry.Parse("M8,1.5 A6.5,6.5 0 1 0 8,14.5 A6.5,6.5 0 1 0 8,1.5 Z M8,6 A2,2 0 1 1 8,10 A2,2 0 1 1 8,6 Z"),
            Width = 15, Height = 15, Stretch = Stretch.Uniform, IsHitTestVisible = false
        })
    ];

    readonly SegmentedChoice _layout = new(LayoutOptions);
    readonly ToggleSwitch _showCover = CreateSwitch("显示封面");
    readonly ToggleSwitch _showArtist = CreateSwitch("显示艺人");
    readonly ToggleSwitch _showAlbum = CreateSwitch("显示专辑");
    readonly ToggleSwitch _showProgress = CreateSwitch("显示进度条");
    readonly ToggleSwitch _showStatusBadge = CreateSwitch("显示状态徽章");
    readonly ToggleSwitch _useCoverAccent = CreateSwitch("提取封面主题色");
    readonly ToggleSwitch _hideWhenIdle = CreateSwitch("空闲时自动隐藏");
    readonly FANumberBox _cornerRadius = new() {
        Minimum = NowPlayingElement.MinCornerRadius,
        Maximum = NowPlayingElement.MaxCornerRadius,
        SpinButtonPlacementMode = FANumberBoxSpinButtonPlacementMode.Compact,
        HorizontalAlignment = HorizontalAlignment.Stretch
    };

    readonly Control _albumRow;
    readonly Control _cornerRadiusField;

    NowPlayingElement? _target;
    bool _refreshing;

    NowPlayingElement? Editing => _refreshing ? null : _target;

    public NowPlayingInspector() {
        AutomationProperties.SetName(_layout, "布局样式");
        AutomationProperties.SetName(_cornerRadius, "封面圆角（DIP）");

        _layout.SelectionChanged += index => {
            if (Editing is { } target && index >= 0 && index < Layouts.Length)
                target.Layout = Layouts[index];
        };

        _showCover.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowCover = _showCover.IsChecked == true;
        };
        _showArtist.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowArtist = _showArtist.IsChecked == true;
        };
        _showAlbum.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowAlbum = _showAlbum.IsChecked == true;
        };
        _showProgress.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowProgress = _showProgress.IsChecked == true;
        };
        _showStatusBadge.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.ShowStatusBadge = _showStatusBadge.IsChecked == true;
        };
        _useCoverAccent.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.UseCoverAccent = _useCoverAccent.IsChecked == true;
        };
        _hideWhenIdle.IsCheckedChanged += (_, _) => {
            if (Editing is { } target) target.HideWhenIdle = _hideWhenIdle.IsChecked == true;
        };

        _cornerRadius.ValueChanged += (_, e) => {
            if (Editing is not { } target)
                return;
            if (e.NewValue is >= NowPlayingElement.MinCornerRadius and <= NowPlayingElement.MaxCornerRadius)
                target.CoverCornerRadius = e.NewValue;
            else
                Refresh(target);
        };

        _albumRow = ToggleRow("显示专辑", _showAlbum);
        _cornerRadiusField = Field("封面圆角（DIP）", _cornerRadius);

        Content = new StackPanel {
            Spacing = 10,
            Children = {
                Field("布局样式", _layout),
                ToggleRow("显示封面", _showCover),
                _cornerRadiusField,
                ToggleRow("显示艺人", _showArtist),
                _albumRow,
                ToggleRow("显示进度条", _showProgress),
                ToggleRow("显示状态徽章", _showStatusBadge),
                ToggleRow("封面主题色", _useCoverAccent),
                ToggleRow("空闲时隐藏", _hideWhenIdle)
            }
        };
    }

    static ToggleSwitch CreateSwitch(string name) {
        var sw = new ToggleSwitch {
            OnContent = null,
            OffContent = null,
            MinWidth = 0,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(sw, name);
        return sw;
    }

    static StackPanel Field(string label, Control control) => new() {
        Spacing = 4,
        Children = { new TextBlock { Text = label }, control }
    };

    static Avalonia.Controls.Grid ToggleRow(string label, ToggleSwitch toggle) {
        var grid = new Avalonia.Controls.Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8,
            MinHeight = 28
        };
        var text = new TextBlock {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        grid.Children.Add(text);
        grid.Children.Add(toggle);
        Avalonia.Controls.Grid.SetColumn(toggle, 1);
        return grid;
    }

    public void Mount(NowPlayingElement target, InspectorContext context) {
        _target = target;
        target.PropertyChanged += OnChanged;
        Refresh(target);
    }

    public void Unmount() {
        if (_target is not null)
            _target.PropertyChanged -= OnChanged;
        _target = null;
    }

    void OnChanged(object? sender, PropertyChangedEventArgs e) => Refresh((NowPlayingElement)sender!);

    void Refresh(NowPlayingElement target) {
        _refreshing = true;
        try {
            _layout.SelectedIndex = Array.IndexOf(Layouts, target.Layout);
            _showCover.IsChecked = target.ShowCover;
            _showArtist.IsChecked = target.ShowArtist;
            _showAlbum.IsChecked = target.ShowAlbum;
            _showProgress.IsChecked = target.ShowProgress;
            _showStatusBadge.IsChecked = target.ShowStatusBadge;
            _useCoverAccent.IsChecked = target.UseCoverAccent;
            _hideWhenIdle.IsChecked = target.HideWhenIdle;
            _cornerRadius.Value = target.CoverCornerRadius;

            _albumRow.IsVisible = target.Layout != NowPlayingLayout.Compact;
            _cornerRadiusField.IsVisible = target.ShowCover && target.Layout != NowPlayingLayout.Vinyl;
        } finally {
            _refreshing = false;
        }
    }
}
