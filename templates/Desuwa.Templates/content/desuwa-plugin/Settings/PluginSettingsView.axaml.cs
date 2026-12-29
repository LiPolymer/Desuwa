using Avalonia.Controls;
using Avalonia.Interactivity;
using Desuwa.Framework.Plugins;

namespace DesuwaPlugin.Settings;

public sealed partial class PluginSettingsView : UserControl {
    readonly PluginEnvironment? _environment;
    readonly PluginConfig _config;

    public PluginSettingsView() : this(null) { }

    public PluginSettingsView(PluginEnvironment? environment) {
        _environment = environment;
        _config = environment?.LoadConfig<PluginConfig>() ?? new PluginConfig();
        InitializeComponent();
        ApiVersionText.Text = $"框架 API 版本：v{PluginApiVersion.Current}";
        MessageBox.Text = _config.DefaultMessage;
    }

    void OnSaveClick(object? sender, RoutedEventArgs e) {
        _config.DefaultMessage = MessageBox.Text ?? "";
        _environment?.SaveConfig(_config);
        StatusText.Text = "已保存到插件数据目录。";
    }
}
