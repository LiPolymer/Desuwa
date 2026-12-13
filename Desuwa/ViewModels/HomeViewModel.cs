using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Desuwa.Models;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;

namespace Desuwa.ViewModels;

public sealed record DesktopModeOption(DesktopMode Mode, string Description);

public sealed record WallpaperOption(string? SceneId, string Name);

public sealed partial class DisplayFpsOption : ObservableObject {
    public int? FpsValue { get; }

    [ObservableProperty] public partial string Name { get; internal set; }

    public DisplayFpsOption(string name, int? fpsValue) {
        Name = name;
        FpsValue = fpsValue;
    }
}

public sealed record SaveFailureItemViewModel(string SceneId, string SceneName, string Message) {
    public string DisplayText => string.IsNullOrWhiteSpace(SceneName) ? Message : $"{SceneName}：{Message}";
}

public sealed partial class DisplayItemViewModel : ViewModelBase {
    readonly Func<string, string?, bool> _onAssign;
    readonly Action<string, int?> _onSetTargetFps;
    readonly Action<string> _onEdit;
    readonly DisplayFpsOption _vsyncOption;
    string? _assignedSceneId;
    int? _targetFpsOverride;
    bool _syncing;

    public string PersistentId { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Title)), NotifyPropertyChangedFor(nameof(HasDistinctName)),
     NotifyPropertyChangedFor(nameof(SelectorAutomationName)), NotifyPropertyChangedFor(nameof(FpsSelectorAutomationName))]
    public partial int Number { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasDistinctName))]
    public partial string Name { get; private set; }
    [ObservableProperty] public partial bool IsPrimary { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ResolutionText))]
    public partial int Width { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ResolutionText))]
    public partial int Height { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ResolutionText))]
    public partial double RefreshRateHz { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ScaleText))]
    public partial double Scale { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsRunning)), NotifyPropertyChangedFor(nameof(IsWarningStatus)),
     NotifyPropertyChangedFor(nameof(IsErrorStatus))]
    public partial string StatusText { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasError)), NotifyPropertyChangedFor(nameof(IsErrorStatus))]
    public partial string? ErrorNotice { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsWarningStatus))]
    public partial bool IsPaused { get; private set; }
    [ObservableProperty] public partial bool CanEdit { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<WallpaperOption> WallpaperOptions { get; private set; }
    [ObservableProperty] public partial WallpaperOption? SelectedWallpaper { get; set; }
    public IReadOnlyList<DisplayFpsOption> FpsOptions { get; }
    [ObservableProperty] public partial DisplayFpsOption? SelectedFpsOption { get; set; }

    public string Title => $"显示器 {Number}";
    public bool HasDistinctName => !string.IsNullOrWhiteSpace(Name) && !string.Equals(Name, Title, StringComparison.Ordinal);
    public string SelectorAutomationName => $"显示器 {Number} 壁纸";
    public string FpsSelectorAutomationName => $"显示器 {Number} 帧率上限";
    public string ResolutionText => $"{Width} × {Height} · {RoundRefreshRateHz(RefreshRateHz)} Hz";
    public string ScaleText => $"缩放 {Scale:0%}";
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorNotice);
    public bool IsRunning => StatusText is "运行中" or "编辑中";
    public bool IsWarningStatus => IsPaused || StatusText == "正在恢复";
    public bool IsErrorStatus => HasError || StatusText == "加载失败";
    public IRelayCommand EditCommand { get; }

    internal DisplayItemViewModel(
        DisplayInfo info,
        IReadOnlyList<WallpaperOption> options,
        Func<string, string?, bool> onAssign,
        Action<string, int?> onSetTargetFps,
        Action<string> onEdit) {
        PersistentId = info.PersistentId;
        _onAssign = onAssign;
        _onSetTargetFps = onSetTargetFps;
        _onEdit = onEdit;
        Name = string.Empty;
        StatusText = string.Empty;
        WallpaperOptions = options;
        _vsyncOption = new DisplayFpsOption(FormatVsyncLabel(info.RefreshRateHz), FrameRateLimits.VSync);
        FpsOptions = [
            new DisplayFpsOption("跟随默认", null),
            new DisplayFpsOption("30 FPS", FrameRateLimits.Fps30),
            new DisplayFpsOption("60 FPS", FrameRateLimits.Fps60),
            new DisplayFpsOption("120 FPS", FrameRateLimits.Fps120),
            new DisplayFpsOption("165 FPS", FrameRateLimits.Fps165),
            new DisplayFpsOption("240 FPS", FrameRateLimits.Fps240),
            new DisplayFpsOption("无限制", FrameRateLimits.Unlimited),
            _vsyncOption
        ];
        EditCommand = new RelayCommand(() => _onEdit(PersistentId));
        Sync(info, options);
    }

    internal void Sync(DisplayInfo info, IReadOnlyList<WallpaperOption> options) {
        _syncing = true;
        try {
            Number = info.Number;
            Name = info.Name;
            IsPrimary = info.IsPrimary;
            Width = info.Width;
            Height = info.Height;
            RefreshRateHz = info.RefreshRateHz;
            Scale = info.Scale;
            StatusText = info.StatusText;
            ErrorNotice = info.ErrorNotice;
            IsPaused = info.IsPaused;
            CanEdit = info.CanEdit;
            _assignedSceneId = info.AssignedSceneId;
            _targetFpsOverride = info.TargetFpsOverride;

            _vsyncOption.Name = FormatVsyncLabel(info.RefreshRateHz);

            bool optionsChanged = !ReferenceEquals(WallpaperOptions, options);
            if (optionsChanged)
                WallpaperOptions = options;

            var target = FindOption(options, info.AssignedSceneId);
            SelectedWallpaper = target;
            if (optionsChanged)
                OnPropertyChanged(nameof(SelectedWallpaper));

            SelectedFpsOption = FindFpsOption(info.TargetFpsOverride);
        } finally {
            _syncing = false;
        }
    }

    partial void OnSelectedWallpaperChanged(WallpaperOption? value) {
        if (_syncing || value is null)
            return;
        if (string.Equals(_assignedSceneId, value.SceneId, StringComparison.Ordinal))
            return;

        if (!_onAssign(PersistentId, value.SceneId))
            Dispatcher.UIThread.Post(RevertSelection);
    }

    partial void OnSelectedFpsOptionChanged(DisplayFpsOption? value) {
        if (_syncing || value is null)
            return;
        if (_targetFpsOverride == value.FpsValue)
            return;

        _targetFpsOverride = value.FpsValue;
        _onSetTargetFps(PersistentId, value.FpsValue);
    }

    void RevertSelection() {
        _syncing = true;
        try {
            SelectedWallpaper = FindOption(WallpaperOptions, _assignedSceneId);
            OnPropertyChanged(nameof(SelectedWallpaper));
        } finally {
            _syncing = false;
        }
    }

    DisplayFpsOption FindFpsOption(int? targetFpsOverride) =>
        FpsOptions.FirstOrDefault(o => o.FpsValue == targetFpsOverride)
        ?? FpsOptions[0];

    static int RoundRefreshRateHz(double refreshRateHz) =>
        double.IsFinite(refreshRateHz) && refreshRateHz > 0
            ? Math.Max(1, (int)Math.Round(refreshRateHz))
            : 60;

    static string FormatVsyncLabel(double refreshRateHz) =>
        $"垂直同步 ({RoundRefreshRateHz(refreshRateHz)} Hz)";

    static WallpaperOption FindOption(IReadOnlyList<WallpaperOption> options, string? sceneId) =>
        options.FirstOrDefault(o => string.Equals(o.SceneId, sceneId, StringComparison.Ordinal))
        ?? options[0];
}

public sealed partial class HomeViewModel : ViewModelBase {
    static readonly WallpaperOption NoneWallpaperOption = new(null, "无壁纸（原生桌面）");

    readonly SceneLibrary _library;
    readonly AppSettings _settings;
    readonly Window _owner;
    IReadOnlyList<WallpaperOption> _wallpaperOptions = [NoneWallpaperOption];

    public IReadOnlyList<DesktopModeOption> Modes { get; } = [
        new(DesktopMode.Wallpaper, "画布位于原生图标下方，保留 Windows 桌面交互。"),
        new(DesktopMode.Coup, "画布位于原生图标上方，可能拦截桌面点击。")
    ];

    [ObservableProperty] public partial DesktopModeOption SelectedMode { get; set; }
    [ObservableProperty] public partial IReadOnlyList<SaveFailureItemViewModel> SaveFailures { get; private set; } = [];
    public ObservableCollection<DisplayItemViewModel> DisplayItems { get; } = [];
    public bool HasSceneNotices => Desktop.SceneNotices.Count > 0;

    public DesktopService Desktop { get; }
    public IRelayCommand IdentifyDisplaysCommand { get; }

    internal HomeViewModel(DesktopService desktop, SceneLibrary library, AppSettings settings, Window owner) {
        Desktop = desktop;
        _library = library;
        _settings = settings;
        _owner = owner;
        SelectedMode = Modes.FirstOrDefault(m => m.Mode == settings.DesktopMode) ?? Modes[0];
        IdentifyDisplaysCommand = new RelayCommand(desktop.IdentifyDisplays);

        Desktop.PropertyChanged += OnDesktopPropertyChanged;
        Desktop.ActiveSceneChanged += SyncDisplays;
        RefreshLibrary();
    }

    internal void RefreshLibrary() {
        var next = new List<WallpaperOption>(_library.Presets.Count + 1) { NoneWallpaperOption };
        foreach (var preset in _library.Presets)
            next.Add(new WallpaperOption(preset.Id, preset.Name));

        if (!OptionsEqual(_wallpaperOptions, next))
            _wallpaperOptions = next;

        SyncDisplays();
        SyncSaveFailures();
    }

    partial void OnSelectedModeChanged(DesktopModeOption value) {
        if (value is null)
            return;
        _settings.DesktopMode = value.Mode;
        _settings.Save();
        if (Desktop.IsEnabled)
            Desktop.Enable(value.Mode);
    }

    [RelayCommand]
    void ToggleDesktop() {
        if (Desktop.IsEnabled)
            Desktop.Disable();
        else
            Desktop.Enable(SelectedMode.Mode);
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

    bool OnAssignDisplay(string persistentId, string? sceneId) =>
        Desktop.AssignDisplay(persistentId, sceneId, enable: false);

    void OnSetDisplayTargetFps(string persistentId, int? fpsOverride) =>
        Desktop.SetDisplayTargetFps(persistentId, fpsOverride);

    void OnEditDisplay(string persistentId) => Desktop.EditDisplay(persistentId);

    void OnDesktopPropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(DesktopService.Displays))
            SyncDisplays();
        else if (e.PropertyName == nameof(DesktopService.SaveFailures))
            SyncSaveFailures();
        else if (e.PropertyName == nameof(DesktopService.SceneNotices))
            OnPropertyChanged(nameof(HasSceneNotices));
    }

    void SyncDisplays() {
        var existingById = new Dictionary<string, Queue<DisplayItemViewModel>>(StringComparer.OrdinalIgnoreCase);
        foreach (var existing in DisplayItems) {
            if (!existingById.TryGetValue(existing.PersistentId, out var queue)) {
                queue = new Queue<DisplayItemViewModel>();
                existingById[existing.PersistentId] = queue;
            }
            queue.Enqueue(existing);
        }

        var desired = new List<DisplayItemViewModel>(Desktop.Displays.Count);
        foreach (var info in Desktop.Displays) {
            DisplayItemViewModel item;
            if (existingById.TryGetValue(info.PersistentId, out var queue) && queue.Count > 0) {
                item = queue.Dequeue();
                item.Sync(info, _wallpaperOptions);
            } else {
                item = new DisplayItemViewModel(info, _wallpaperOptions, OnAssignDisplay, OnSetDisplayTargetFps, OnEditDisplay);
            }
            desired.Add(item);
        }

        if (DisplayItems.Count == desired.Count) {
            bool same = true;
            for (int i = 0; i < desired.Count; i++) {
                if (!ReferenceEquals(DisplayItems[i], desired[i])) {
                    same = false;
                    break;
                }
            }
            if (same)
                return;
        }

        DisplayItems.Clear();
        foreach (var item in desired)
            DisplayItems.Add(item);
    }

    void SyncSaveFailures() {
        var failures = Desktop.SaveFailures;
        if (failures.Count == 0) {
            if (SaveFailures.Count > 0)
                SaveFailures = [];
            return;
        }

        var items = new SaveFailureItemViewModel[failures.Count];
        for (int i = 0; i < failures.Count; i++) {
            var issue = failures[i];
            items[i] = new SaveFailureItemViewModel(issue.SceneId, GetPresetName(issue.SceneId), issue.Message);
        }
        SaveFailures = items;
    }

    string GetPresetName(string sceneId) =>
        _library.Presets.FirstOrDefault(p => string.Equals(p.Id, sceneId, StringComparison.Ordinal))?.Name ?? sceneId;

    static bool OptionsEqual(IReadOnlyList<WallpaperOption> a, IReadOnlyList<WallpaperOption> b) {
        if (a.Count != b.Count)
            return false;
        for (int i = 0; i < a.Count; i++) {
            if (!string.Equals(a[i].SceneId, b[i].SceneId, StringComparison.Ordinal) ||
                !string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal)) {
                return false;
            }
        }
        return true;
    }
}
