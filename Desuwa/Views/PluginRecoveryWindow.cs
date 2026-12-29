using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Services;

namespace Desuwa.Views;

internal sealed class PluginRecoveryWindow : Window {
    readonly TaskCompletionSource<PluginBootMode> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PluginRecoveryWindow(PluginBootRecord? previous) {
        Title = "Desuwa";
        Width = 490;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        void Add(string label, PluginBootMode choice, bool primary = false) {
            var button = new Button { Content = label, IsDefault = primary, IsCancel = choice == PluginBootMode.Exit };
            if (primary) button.Classes.Add("accent");
            button.Click += (_, _) => { _result.TrySetResult(choice); Close(); };
            actions.Children.Add(button);
        }
        if (previous != null) {
            Add("安全模式启动", PluginBootMode.Safe, true);
            Add("仍然正常启动", PluginBootMode.Normal);
        }
        Add("退出", PluginBootMode.Exit, previous == null);
        var last = previous?.PluginId == null ? "" : $"\n最后尝试加载：{previous.PluginId} v{previous.Version}（不一定是故障原因）";
        string stage = previous?.Stage switch {
            "Preparing" => "准备插件",
            "Loading" => "加载插件",
            "Services" => "初始化服务",
            "Navigation" => "创建页面",
            "Wallpaper" => "恢复壁纸",
            _ => "未知阶段"
        };
        Content = new StackPanel {
            Margin = new Thickness(24), Spacing = 16,
            Children = {
                new TextBlock { Text = previous == null ? "已有实例正在管理插件" : "上次启动未完成", FontSize = 21, FontWeight = FontWeight.SemiBold },
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = previous == null ? "请使用已启动的 Desuwa，或等它退出后再启动。" :
                    $"启动阶段：{stage}{last}\n\n安全模式仅加载内置插件，不自动恢复壁纸。你可以检查、禁用或移除外部插件。" },
                actions
            }
        };
        Closed += (_, _) => _result.TrySetResult(PluginBootMode.Exit);
    }

    internal Task<PluginBootMode> ChooseAsync() {
        Show();
        Activate();
        return _result.Task;
    }
}
