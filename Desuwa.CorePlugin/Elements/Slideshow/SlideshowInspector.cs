using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.CorePlugin.Sources.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Slideshow;

internal static class SlideshowInspector {
    internal static Control BuildStatusBar(SlideshowElement target, InspectorContext context) {
        var countText = new TextBlock {
            FontSize = 12,
            Opacity = 0.75,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var nextButton = new Button { Content = "下一张" };
        nextButton.Click += (_, _) => target.RequestNext();

        void Sync() {
            var images = MediaFiles.ScanImages(target.Source.Resolve(context.Services));
            countText.Text = target.Source is null
                ? "请选择包含壁纸图片的本地文件夹。"
                : $"共检测到 {images.Length} 张可用图片";
            nextButton.IsEnabled = images.Length > 1;
        }
        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName is null or "" or nameof(SlideshowElement.Source))
                Sync();
        }
        target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => target.PropertyChanged -= OnChanged);
        Sync();

        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            ColumnSpacing = 8
        };
        grid.Children.Add(countText);
        Grid.SetColumn(nextButton, 1);
        grid.Children.Add(nextButton);
        return grid;
    }
}
