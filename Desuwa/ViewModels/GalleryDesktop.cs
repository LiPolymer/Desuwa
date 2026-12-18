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

        string selectedId = editable[0];
        var groupName = $"edit-scene-{Guid.NewGuid():N}";
        var list = new StackPanel { Spacing = 8 };

        for (int i = 0; i < editable.Count; i++) {
            var sceneId = editable[i];
            var sceneName = GetPresetName(sceneId);
            var displays = Desktop.GetDisplaysForScene(sceneId);
            var displaySummary = displays.Count > 0
                ? string.Join("、", displays.Select(static d => $"显示器 {d.Number}"))
                : string.Empty;

            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock {
                Text = sceneName,
                FontWeight = FontWeight.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            if (!string.IsNullOrEmpty(displaySummary)) {
                content.Children.Add(new TextBlock {
                    Text = displaySummary,
                    FontSize = 12,
                    Opacity = 0.72
                });
            }

            var radio = new RadioButton {
                GroupName = groupName,
                IsChecked = i == 0,
                Content = content
            };
            radio.IsCheckedChanged += (_, _) => {
                if (radio.IsChecked == true)
                    selectedId = sceneId;
            };
            list.Children.Add(radio);
        }

        var result = await new FAContentDialog {
            Title = "选择要编辑的壁纸场景",
            Content = new StackPanel {
                Spacing = 12,
                Children = {
                    new TextBlock {
                        Text = "当前有多套壁纸正在不同显示器上运行，请选择要编辑的场景：",
                        TextWrapping = TextWrapping.Wrap
                    },
                    list
                }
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
