using Desuwa.Framework.Plugins;

namespace Desuwa.CorePlugin.Modifiers.Motion;

internal static class MotionModifiers {
    internal static void Register(PluginBuilder builder) {
        builder.Service(static () => new MotionPhases());
        ParallaxModifier.Register(builder);
        CursorSpotlightModifier.Register(builder);
        FloatModifier.Register(builder);
        RotateModifier.Register(builder);
    }
}
