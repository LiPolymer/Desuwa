using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Controls;

internal static class InspectorFieldPair {
    internal static Grid Create(Control first, Control second, string? firstLabel = null, string? secondLabel = null) {
        // Keep the editors on a shared centerline even if one heading wraps.
        var grid = new Grid {
            ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,Auto"),
            ColumnSpacing = 10, RowSpacing = 4
        };
        Add(first, firstLabel, 0);
        Add(second, secondLabel, 1);
        return grid;

        void Add(Control editor, string? label, int column) {
            if ((editor is DriverField field ? field.Editor : editor) is ScrubNumber number) {
                label ??= number.Label;
                number.Label = null;
            }
            var title = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(title, column);
            grid.Children.Add(title);
            var host = new Decorator { Child = editor, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(host, column);
            Grid.SetRow(host, 1);
            grid.Children.Add(host);
        }
    }
}
