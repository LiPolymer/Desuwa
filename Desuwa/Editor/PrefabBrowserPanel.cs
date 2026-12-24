using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Prefabs;
using Desuwa.Services;
using FluentAvalonia.UI.Controls;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;

namespace Desuwa.Editor;

/// <summary>
/// Lists Element Prefabs from the active scene bundle and the user's global library,
/// supporting drag-to-canvas instantiation and management actions.
/// </summary>
internal sealed class PrefabBrowserPanel : ScrollViewer, IDisposable {
    readonly ScopedAssetServices _scoped;
    readonly Action<Guid>? _editPrefab;
    readonly Window _owner;
    readonly StackPanel _list = new() { Spacing = 10 };

    internal PrefabBrowserPanel(ScopedAssetServices scoped, Action<Guid>? editPrefab, Window owner) {
        _scoped = scoped;
        _editPrefab = editPrefab;
        _owner = owner;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        Content = _list;

        _scoped.GlobalPrefabs.ListChanged += Rebuild;
        if (_scoped.Bundle != null)
            _scoped.Bundle.Prefabs.ListChanged += Rebuild;

        Rebuild();
    }

    void Rebuild() {
        _list.Children.Clear();
        bool any = false;

        if (_scoped.Bundle != null) {
            var local = _scoped.Bundle.Prefabs.List();
            if (local.Count > 0) {
                any = true;
                _list.Children.Add(BuildSection("当前壁纸素材集", local, _scoped.Bundle.Prefabs, isLocal: true));
            }
        }

        var global = _scoped.GlobalPrefabs.List();
        if (global.Count > 0) {
            any = true;
            _list.Children.Add(BuildSection("我的预置库", global, _scoped.GlobalPrefabs, isLocal: false));
        }

        if (!any) {
            _list.Children.Add(new TextBlock {
                Text = "还没有预置。\n在场景树中右键任意容器并选择「保存为预置…」，或导入包含预置的壁纸包。",
                FontSize = 13,
                Opacity = 0.72,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                Margin = new Thickness(16, 48)
            });
        }
    }

    StackPanel BuildSection(string heading, System.Collections.Generic.IReadOnlyList<PrefabIndexRow> rows, PrefabLibrary library, bool isLocal) {
        var title = new TextBlock { Text = heading, FontSize = 12, FontWeight = FontWeight.SemiBold };
        title.Bind(TextBlock.ForegroundProperty, title.GetResourceObservable("TextFillColorSecondaryBrush"));
        var section = new StackPanel { Spacing = 6, Children = { title } };
        foreach (var row in rows)
            section.Children.Add(BuildCard(row, library, isLocal));
        return section;
    }

    Border BuildCard(PrefabIndexRow row, PrefabLibrary library, bool isLocal) {
        var icon = new FluentIcon { Icon = FluentGlyph.Cube, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        icon.Bind(FluentIcon.ForegroundProperty, icon.GetResourceObservable("AccentTextFillColorPrimaryBrush"));

        var name = new TextBlock {
            Text = row.Name,
            FontSize = 13,
            FontWeight = FontWeight.Medium,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var meta = new TextBlock {
            Text = $"Element 预置 · 更新于 {row.UpdatedAt:MM-dd HH:mm}",
            FontSize = 11,
            Opacity = 0.7
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 10 };
        var textStack = new StackPanel { Spacing = 2, Children = { name, meta } };
        Grid.SetColumn(textStack, 1);
        grid.Children.Add(icon);
        grid.Children.Add(textStack);

        var card = new Border {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 9),
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
            Child = grid
        };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("CardBackgroundFillColorDefaultBrush"));
        card.Bind(Border.BorderBrushProperty, card.GetResourceObservable("CardStrokeColorDefaultBrush"));
        ToolTip.SetTip(card, "拖到桌面画布以创建预置实例");

        var menu = new FAMenuFlyout();
        FAMenuFlyoutItem Add(string text, FluentGlyph glyph, Action click) {
            var item = new FAMenuFlyoutItem { Text = text, IconSource = new FluentIconSource { Icon = glyph } };
            item.Click += (_, _) => { menu.Hide(); click(); };
            menu.Items.Add(item);
            return item;
        }
        if (_editPrefab != null)
            Add("编辑预置", FluentGlyph.Edit, () => _editPrefab(row.Id));
        Add("重命名…", FluentGlyph.Rename, () => _ = RenameAsync(row, library));
        if (isLocal)
            Add("保存到我的预置库", FluentGlyph.Save, () => _ = PromoteAsync(row, library));
        menu.Items.Add(new FAMenuFlyoutSeparator());
        Add("删除", FluentGlyph.Delete, () => _ = DeleteAsync(row, library));
        card.ContextFlyout = menu;

        card.PointerPressed += async (_, e) => {
            if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed)
                return;
            if (e.ClickCount == 2 && _editPrefab != null) {
                e.Handled = true;
                _editPrefab(row.Id);
                return;
            }
            card.Opacity = 0.5;
            try {
                await PrefabDrag.StartAsync(e, row.Id, row.Name);
            } finally {
                card.Opacity = 1;
            }
        };

        return card;
    }

    async Task RenameAsync(PrefabIndexRow row, PrefabLibrary library) {
        var input = new TextBox { Text = row.Name, MaxLength = 128 };
        var res = await new FAContentDialog {
            Title = "重命名预置",
            Content = input,
            PrimaryButtonText = "保存",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary
        }.ShowAsync(_owner);
        if (res == FAContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
            library.Rename(row.Id, input.Text);
    }

    async Task PromoteAsync(PrefabIndexRow row, PrefabLibrary localLibrary) {
        var doc = localLibrary.Load(row.Id);
        if (doc == null)
            return;
        try {
            var promoted = await ScopedAssetServices.PromotePrivateAssetsToGlobalAsync(
                doc, _scoped.Bundle, _scoped.GlobalAssets, _scoped.GlobalPrefabs, CancellationToken.None);
            _scoped.GlobalPrefabs.Save(promoted);
        } catch (Exception ex) {
            await new FAContentDialog {
                Title = "保存失败",
                Content = ex.Message,
                CloseButtonText = "确定"
            }.ShowAsync(_owner);
        }
    }

    async Task DeleteAsync(PrefabIndexRow row, PrefabLibrary library) {
        var res = await new FAContentDialog {
            Title = "删除预置",
            Content = $"确定要删除预置“{row.Name}”吗？引用此预置的实例将显示为缺失。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(_owner);
        if (res == FAContentDialogResult.Primary)
            library.Delete(row.Id);
    }

    public void Dispose() {
        _scoped.GlobalPrefabs.ListChanged -= Rebuild;
        if (_scoped.Bundle != null)
            _scoped.Bundle.Prefabs.ListChanged -= Rebuild;
    }
}
