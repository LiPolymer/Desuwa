using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desuwa.ViewModels;

namespace Desuwa.Views;

public partial class GalleryPage : UserControl {
    GalleryViewModel? _vm;
    bool _wide = true;

    public GalleryPage() => InitializeComponent();

    protected override void OnLoaded(RoutedEventArgs e) {
        base.OnLoaded(e);
        AttachViewModel(DataContext as GalleryViewModel);
        if (_vm != null) {
            _vm.SetGalleryVisible(true);
            _wide = Bounds.Width <= 0 || Bounds.Width >= 860;
            _vm.UpdateViewportWidth(Bounds.Width);
        }
        UpdateDrawerLayout();
    }

    protected override void OnUnloaded(RoutedEventArgs e) {
        base.OnUnloaded(e);
        if (_vm != null) {
            _vm.IsDragOver = false;
            _vm.SetGalleryVisible(false);
        }
        AttachViewModel(null);
    }

    void AttachViewModel(GalleryViewModel? vm) {
        if (ReferenceEquals(_vm, vm)) {
            ParameterEditor.Bind(_vm, _vm?.SelectedPreset);
            return;
        }
        if (_vm != null)
            _vm.PropertyChanged -= OnViewModelPropertyChanged;
        _vm = vm;
        if (_vm != null)
            _vm.PropertyChanged += OnViewModelPropertyChanged;
        ParameterEditor.Bind(_vm, _vm?.SelectedPreset);
    }

    void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(GalleryViewModel.SelectedPreset))
            ParameterEditor.Bind(_vm, _vm?.SelectedPreset);
        else if (e.PropertyName == nameof(GalleryViewModel.ShowDetailPane))
            UpdateDrawerLayout();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e) {
        base.OnSizeChanged(e);
        var wide = e.NewSize.Width >= 860;
        if (wide != _wide) {
            _wide = wide;
            UpdateDrawerLayout();
        }
        if (DataContext is GalleryViewModel vm)
            vm.UpdateViewportWidth(e.NewSize.Width);
    }

    void UpdateDrawerLayout() {
        var open = _vm?.ShowDetailPane == true;
        DetailDrawer.Width = _wide ? 320 : double.NaN;
        DetailDrawer.BorderThickness = _wide ? new Thickness(1, 0, 0, 0) : default;
        Grid.SetColumn(DetailDrawer, _wide ? 1 : 0);
        Grid.SetColumnSpan(DetailDrawer, _wide ? 1 : 2);
        MainColumn.IsVisible = _wide || !open;
    }

    void OnCardPointerPressed(object? sender, PointerPressedEventArgs e) {
        if (sender is not Control { DataContext: ScenePresetItemViewModel item } card ||
            DataContext is not GalleryViewModel vm)
            return;

        if (e.Source is Visual source && source.FindAncestorOfType<Button>() != null)
            return;

        card.Focus();
        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed) {
            vm.SelectPresetCommand.Execute(item);
            return;
        }
        if (!props.IsLeftButtonPressed)
            return;

        vm.SelectPresetCommand.Execute(item);
        if (e.ClickCount == 2) {
            e.Handled = true;
            vm.ApplyOrEditCommand.Execute(item);
        }
    }

    void OnCardKeyDown(object? sender, KeyEventArgs e) {
        if (sender is not Border { DataContext: ScenePresetItemViewModel item } card ||
            DataContext is not GalleryViewModel vm)
            return;

        if (e.Source is Visual source && source != card && source.FindAncestorOfType<Button>() != null)
            return;

        if (e.Key is Key.Enter or Key.Space && e.KeyModifiers == KeyModifiers.None) {
            e.Handled = true;
            vm.SelectPresetCommand.Execute(item);
            if (e.Key == Key.Enter && item.CanApplyOrEdit)
                vm.ApplyOrEditCommand.Execute(item);
            return;
        }

        if (e.Key == Key.Apps || (e.Key == Key.F10 && e.KeyModifiers.HasFlag(KeyModifiers.Shift))) {
            e.Handled = true;
            vm.SelectPresetCommand.Execute(item);
            card.ContextFlyout?.ShowAt(card);
            return;
        }

        var cards = MainColumn.GetVisualDescendants()
            .OfType<Border>()
            .Where(static b => b.Classes.Contains("galleryCard") && b.IsEffectivelyVisible)
            .OrderBy(b => b.TranslatePoint(default, MainColumn)?.Y ?? 0)
            .ThenBy(b => b.TranslatePoint(default, MainColumn)?.X ?? 0)
            .ToList();
        var index = cards.IndexOf(card);
        if (index < 0 || cards.Count == 0)
            return;

        int columns = 1;
        if (cards.Count > 1) {
            var y0 = cards[0].TranslatePoint(default, MainColumn)?.Y ?? 0;
            columns = Math.Max(1, cards.Count(c => Math.Abs((c.TranslatePoint(default, MainColumn)?.Y ?? 0) - y0) < 10));
        }

        int? next = e.Key switch {
            Key.Left => index - 1,
            Key.Right => index + 1,
            Key.Up => index - columns,
            Key.Down => index + columns,
            Key.Home => 0,
            Key.End => cards.Count - 1,
            _ => null
        };
        if (next is not { } targetIndex)
            return;

        e.Handled = true;
        targetIndex = Math.Clamp(targetIndex, 0, cards.Count - 1);
        var targetCard = cards[targetIndex];
        targetCard.Focus();
        targetCard.BringIntoView();
        if (targetCard.DataContext is ScenePresetItemViewModel nextItem)
            vm.SelectPresetCommand.Execute(nextItem);
    }
}
