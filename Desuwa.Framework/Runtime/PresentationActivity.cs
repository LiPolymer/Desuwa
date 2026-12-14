using Desuwa.Framework.Elements;

namespace Desuwa.Framework.Runtime;

// Describes what can change the presentation without an edit, not whether a view is safe to preview.
[Flags]
public enum PresentationActivity {
    Static = 0,
    OnChange = 1,
    Animated = 2,
    Pointer = 4
}

public static class SceneActivity {
    public static PresentationActivity Get(Element root) {
        if (!root.IsEnabled)
            return PresentationActivity.Static;

        var activity = root.Activity;
        var modifiers = root.Modifiers;
        for (var i = 0; i < modifiers.Count; i++) {
            var modifier = modifiers[i];
            if (modifier.IsEnabled)
                activity |= modifier.Activity;
        }
        if (root is IContainer container) {
            var children = container.Children;
            for (var i = 0; i < children.Count; i++)
                activity |= Get(children[i]);
        }
        return activity;
    }
}
