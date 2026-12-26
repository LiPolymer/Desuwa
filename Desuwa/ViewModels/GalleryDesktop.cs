using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.ViewModels;

public sealed record SaveFailureItemViewModel(string SceneId, string SceneName, string Message) {
    public string DisplayText => string.IsNullOrWhiteSpace(SceneName) ? Message : $"{SceneName}：{Message}";
}

public sealed partial class GalleryViewModel {
    public DesktopService Desktop => _desktop;
    public string? DesktopNotice => Desktop.Notice == Notice ? null : Desktop.Notice;
    public bool HasSceneNotices => Desktop.SceneNotices.Count > 0;
    public bool HasDesktopAlerts => !string.IsNullOrEmpty(DesktopNotice) || HasSceneNotices || SaveFailures.Count > 0;
    public string? ToggleDesktopTooltip => Desktop.IsEnabled && Desktop.IsPanicHotKeyRegistered
        ? "紧急停用：Ctrl + Shift + Alt + D"
        : null;
    [ObservableProperty] public partial IReadOnlyList<SaveFailureItemViewModel> SaveFailures { get; private set; } = [];

    [RelayCommand]
    void ToggleDesktop() {
        if (Desktop.IsEnabled)
            Desktop.Disable();
        else
            Desktop.Enable();
    }

    [RelayCommand]
    async Task EditDesktopAsync() {
        var editable = Desktop.GetEditableSceneIds();
        if (editable.Count == 0)
            return;
        if (editable.Count == 1) {
            Desktop.EditScene(editable[0]);
            return;
        }

        var editableSet = new HashSet<string>(editable, StringComparer.Ordinal);
        var displays = Desktop.Displays;
        string selectedId = editable[0];

        var topologyItems = new List<Views.DisplayTopologyItem>(displays.Count);
        foreach (var display in displays) {
            bool canEditHere = display.AssignedSceneId is { } id && editableSet.Contains(id) && display.CanEdit;
            topologyItems.Add(new Views.DisplayTopologyItem(
                PersistentId: display.PersistentId,
                Number: display.Number,
                Name: display.Name,
                X: display.X,
                Y: display.Y,
                Width: display.Width,
                Height: display.Height,
                Scale: display.Scale,
                RefreshRateHz: display.RefreshRateHz,
                IsPrimary: display.IsPrimary,
                AssignedSceneId: display.AssignedSceneId,
                AssignedSceneName: display.AssignedSceneId is { } sid ? GetPresetName(sid) : null,
                IsSelectable: canEditHere,
                GroupKey: canEditHere ? display.AssignedSceneId : null));
        }

        var initialDisplay = topologyItems.FirstOrDefault(item => item.IsSelectable && string.Equals(item.GroupKey, selectedId, StringComparison.Ordinal))
            ?? topologyItems.FirstOrDefault(static item => item.IsSelectable);
        if (initialDisplay == null) {
            Desktop.EditScene(selectedId);
            return;
        }
        selectedId = initialDisplay.GroupKey ?? selectedId;

        var topology = new Views.DisplayTopologyView {
            SelectionMode = Views.DisplayTopologySelectionMode.SingleGroup,
            Covers = _previews.Covers,
            Height = ComputeTopologyHeight(topologyItems)
        };
        topology.SetItems(topologyItems, [initialDisplay.PersistentId]);

        var selectionHint = new TextBlock {
            FontSize = 12,
            Opacity = 0.82,
            TextWrapping = TextWrapping.Wrap
        };

        void UpdateSelectionHint() {
            var chosen = topologyItems.FirstOrDefault(item => topology.SelectedIds.Contains(item.PersistentId) && item.GroupKey != null);
            if (chosen?.GroupKey is { } sceneId)
                selectedId = sceneId;
            var sceneName = GetPresetName(selectedId);
            var linked = topologyItems
                .Where(item => string.Equals(item.GroupKey, selectedId, StringComparison.Ordinal))
                .Select(static item => $"显示器 {item.Number}")
                .ToArray();
            selectionHint.Text = linked.Length > 1
                ? $"将编辑「{sceneName}」（{string.Join("、", linked)} 共享此场景）"
                : linked.Length == 1
                    ? $"将编辑「{sceneName}」（{linked[0]}）"
                    : $"将编辑「{sceneName}」";
        }

        topology.SelectionChanged += UpdateSelectionHint;
        UpdateSelectionHint();

        var identify = new Button {
            Content = "识别显示器",
            Padding = new Avalonia.Thickness(10, 4),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        identify.Click += (_, _) => Desktop.IdentifyDisplays();
        Grid.SetColumn(identify, 1);

        var header = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 12,
            Children = {
                new TextBlock {
                    Text = "点击显示器以选择要编辑的壁纸场景：",
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                },
                identify
            }
        };

        var result = await new FAContentDialog {
            Title = "选择要编辑的壁纸场景",
            Content = new StackPanel {
                MinWidth = Math.Min(460, Math.Max(300, _owner.Bounds.Width - 112)),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                Spacing = 10,
                Children = { header, topology, selectionHint }
            },
            PrimaryButtonText = "开始编辑",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(_owner);

        if (result == FAContentDialogResult.Primary)
            Desktop.EditScene(selectedId);
    }

    [RelayCommand]
    void RetrySave(string sceneId) => Desktop.RetrySave(sceneId);

    void SyncSaveFailures() {
        var failures = Desktop.SaveFailures;
        if (failures.Count == 0) {
            if (SaveFailures.Count > 0) {
                SaveFailures = [];
                OnPropertyChanged(nameof(HasDesktopAlerts));
            }
            return;
        }

        var items = new SaveFailureItemViewModel[failures.Count];
        for (int i = 0; i < failures.Count; i++) {
            var issue = failures[i];
            items[i] = new SaveFailureItemViewModel(issue.SceneId, GetPresetName(issue.SceneId), issue.Message);
        }
        SaveFailures = items;
        OnPropertyChanged(nameof(HasDesktopAlerts));
    }
}
