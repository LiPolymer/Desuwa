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

        async void Sync() {
            var source = target.Source;
            var token = context.Lifetime;
            try {
                int count = source == null ? 0 : (await source.ResolveAsync(MediaFiles.Image, context.Services, token)).Length;
                if (target.Source != source || token.IsCancellationRequested) return;
                countText.Text = source == null ? "请选择图片集合。" : $"共 {count} 张图片";
                nextButton.IsEnabled = count > 1 || source is ResourceCollection.Query or ResourceCollection.Folder;
            } catch (OperationCanceledException) when (token.IsCancellationRequested) { }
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
