using System;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal sealed class ElementInspection : StackPanel {
    static readonly FontFamily Mono = new("Cascadia Mono, Consolas, monospace");

    internal ElementInspection(PluginRegistry registry, SceneDocument document, Element element) {
        Spacing = 10;
        var entry = registry[element];
        AddValue("CLR 类型", entry.ModelType.FullName ?? entry.ModelType.Name);
        AddValue("注册 ID", entry.Id);
        AddValue("插件 ID", entry.PluginId);
        AddValue("实例 GUID", element.Id.ToString());

        var fields = entry.GetFields();
        if (fields.Count == 0) {
            AddValue("字段存储键", "无声明字段");
        } else {
            var keys = Value(string.Join("\n", fields.Select(f =>
                $"{f.Id}  ·  {f.Label}{(f.Transient || !f.IsWritable ? "（不持久化）" : "")}")));
            keys.IsVisible = false;
            Children.Add(new InspectorDisclosure($"字段存储键（{fields.Count}）", keys, null));
            Children.Add(keys);
        }

        var refresh = new Button { Content = "刷新快照" };
        var copy = new Button { Content = "复制 JSON" };
        Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { refresh, copy } });
        var status = new TextBlock { FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Children.Add(status);
        var json = new TextBox {
            IsReadOnly = true, AcceptsReturn = true, FontFamily = Mono, FontSize = 12,
            TextWrapping = TextWrapping.NoWrap, Height = 300
        };
        AutomationProperties.SetName(json, "元素 JSON 快照");
        ScrollViewer.SetHorizontalScrollBarVisibility(json, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(json, ScrollBarVisibility.Auto);
        Children.Add(json);

        void Snapshot() {
            try {
                json.Text = new SceneSerializer(registry).SerializeElement(document, element);
                json.CaretIndex = 0;
                copy.IsEnabled = true;
                status.IsVisible = false;
            } catch (Exception ex) {
                // A plugin's state writer can fail independently of the rest of the inspector.
                json.Text = null;
                copy.IsEnabled = false;
                status.Text = $"无法生成元素快照：{ex.Message}";
                status.IsVisible = true;
            }
        }

        refresh.Click += (_, _) => Snapshot();
        copy.Click += async (_, _) => {
            if (json.Text is not { } text) return;
            try {
                if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) {
                    await clipboard.SetTextAsync(text);
                    status.Text = "已复制 JSON 快照";
                } else {
                    status.Text = "剪贴板不可用";
                }
            } catch (Exception ex) when (ex is COMException or InvalidOperationException or NotSupportedException) {
                status.Text = $"复制失败：{ex.Message}";
            }
            status.IsVisible = true;
        };
        Snapshot();
    }

    void AddValue(string label, string text) => Children.Add(new StackPanel {
        Spacing = 2,
        Children = { new TextBlock { Text = label, FontSize = 12, Opacity = 0.75 }, Value(text) }
    });

    static SelectableTextBlock Value(string text) => new() {
        Text = text, FontFamily = Mono, FontSize = 12, TextWrapping = TextWrapping.Wrap
    };
}
