using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using Desuwa.Framework.Plugins;

namespace Desuwa.Services;

internal sealed partial class ExperienceSettings(AppSettings settings, string? path = null) : ObservableObject, IExperienceSettings {
    [ObservableProperty] public partial string? SaveError { get; private set; }

    public bool InterfaceAnimations {
        get => settings.InterfaceAnimations;
        set => Change(settings.InterfaceAnimations, value, v => settings.InterfaceAnimations = v);
    }

    public bool PowerMode {
        get => settings.PowerMode;
        set => Change(settings.PowerMode, value, v => settings.PowerMode = v);
    }

    public bool DevMode {
        get => settings.DevMode;
        set => Change(settings.DevMode, value, v => settings.DevMode = v);
    }

    void Change(bool previous, bool value, Action<bool> set, [CallerMemberName] string? property = null) {
        if (previous == value) return;
        set(value);
        try {
            settings.SaveChecked(path);
            SaveError = null;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            set(previous);
            SaveError = $"无法保存模式设置：{ex.Message}";
        }
        OnPropertyChanged(property);
    }
}
