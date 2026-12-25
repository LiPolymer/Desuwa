using Avalonia.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Image;

internal static class ImageInspector {
    internal static Control BuildAnimationSection(ImageElement target, InspectorContext context) {
        var frameInfo = new TextBlock { FontSize = 12, Opacity = 0.75 };
        var playback = context.EditFields(target, ImageElement.IsPlayingField, ImageElement.PlaybackSpeedField);
        var panel = new StackPanel {
            Spacing = 6,
            Children = { frameInfo, playback }
        };

        void Sync() {
            panel.IsVisible = target.FrameCount > 1;
            if (target.FrameCount > 1)
                frameInfo.Text = $"动图播放 · 共 {target.FrameCount} 帧";
        }

        target.FrameCountChanged += Sync;
        context.Lifetime.Register(() => target.FrameCountChanged -= Sync);
        Sync();
        return panel;
    }
}
