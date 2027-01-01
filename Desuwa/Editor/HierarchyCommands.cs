using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Prefabs;
using Desuwa.Framework.Scene;

namespace Desuwa.Editor;

internal sealed class HierarchyCommands(SceneSession scene, EditorWorkspace workspace, Action openCatalog,
    PrefabActions? prefabs = null, Func<Window>? getOwner = null) {
    readonly SceneSerializer _serializer = new(scene.Registry);
    internal Element Root => scene.Document.Root;
    internal PluginRegistry Registry => scene.Registry;
    internal PrefabActions? Prefabs => prefabs;
    internal Window? Owner => getOwner?.Invoke();
    internal IReadOnlyList<Element> Selection => workspace.Selection;
    // A workspace selection always consists of siblings.
    internal bool CanEdit => Selection.Count != 0 && BelongsToDocument(Selection[0]);
    internal bool CanRename => Selection.Count == 1 && CanEdit;
    internal bool CanDelete => CanEdit && Selection[0].Parent != null;
    internal bool CanDuplicate => CanDelete;

    internal IContainer? AddTarget => Selection switch {
        [] => (IContainer)Root,
        _ when !CanEdit => null,
        [IContainer container] => container,
        _ => Selection[0].Parent
    };

    internal void OpenCatalog() => openCatalog();
    internal void Select(Element? element, bool extend) => workspace.Select(element, extend);

    internal void SetEnabled(bool value) {
        if (!CanEdit)
            return;
        workspace.EditStructure(() => {
            foreach (var element in Selection)
                if (element.Parent != null)
                    element.IsEnabled = value;
        });
    }

    internal void SetLocked(bool value) {
        if (!CanDelete)
            return;
        workspace.EditStructure(() => {
            foreach (var element in Selection)
                if (element.Parent != null)
                    element.IsLocked = value;
        });
    }

    internal void SetElementEnabled(Element element, bool value) {
        if (element.Parent == null || !BelongsToDocument(element))
            return;
        workspace.EditStructure(() => element.IsEnabled = value);
    }

    internal void SetElementLocked(Element element, bool value) {
        if (element.Parent == null || !BelongsToDocument(element))
            return;
        workspace.EditStructure(() => element.IsLocked = value);
    }

    internal void Delete() {
        if (!CanDelete)
            return;
        var parent = Selection[0].Parent!;
        workspace.EditStructure(() => {
            if (scene.Document.Board.IsEmpty) {
                foreach (var element in Selection) parent.Children.Remove(element);
            } else {
                var edits = new BlockEdits(scene);
                foreach (var element in Selection) edits.RemoveElement(element);
            }
        }, []);
    }

    internal void Duplicate() {
        if (!CanDuplicate)
            return;
        var parent = Selection[0].Parent!;
        var copies = new List<Element>(Selection.Count);
        workspace.EditStructure(() => {
            copies.AddRange(_serializer.DuplicateSiblings(scene.Document, Selection));
            foreach (var copy in copies) {
                var name = string.IsNullOrWhiteSpace(copy.Name) ? Registry[copy].Catalog?.Name ?? "组件" : copy.Name;
                copy.Name = NextName(parent, $"{name} 副本");
            }
        }, copies);
    }

    internal async ValueTask<bool> CreateAsync(ElementCatalogEntry entry, Window owner, CancellationToken cancellationToken) {
        // A picker can outlive its initial selection, destination, or even the editor.
        if (AddTarget is not { } destination)
            return false;
        var context = new ElementCreationContext(owner, scene.Services, cancellationToken);
        var element = await entry.CreateAsync(context);
        if (cancellationToken.IsCancellationRequested || element == null || !BelongsToDocument((Element)destination))
            return false;
        Insert(destination, element, entry.Name, InsertionPoint(destination));
        return true;
    }

    internal bool DropElement(Canvas overlay, Point point, Element element, string name) {
        workspace.Activate(overlay);
        var destination = (IContainer)Root;
        if (!workspace.ActiveLayer.ChildSpace(destination).TryInvert(out var inverse))
            return false;
        Insert(destination, element, name, point.Transform(inverse));
        return true;
    }

    internal bool DropPrefab(Canvas overlay, Point point, Guid prefabId, string name) =>
        DropElement(overlay, point, new PrefabElement { Name = name, PrefabId = prefabId }, name);

    void Insert(IContainer destination, Element element, string name, Point point) {
        if (element.Parent != null || element == Root)
            throw new InvalidOperationException("组件创建器应返回尚未加入场景的新元素。");
        if (string.IsNullOrWhiteSpace(element.Name))
            element.Name = NextName(destination, name);
        workspace.EditStructure(() => {
            destination.Children.Add(element);
            Position(destination, element, point);
        }, [element]);
    }

    static string NextName(IContainer parent, string name) {
        if (!parent.Children.Any(child => child.Name == name))
            return name;
        var names = parent.Children.Select(child => child.Name).ToHashSet();
        for (int i = 2; ; i++) {
            var candidate = $"{name} {i}";
            if (!names.Contains(candidate))
                return candidate;
        }
    }

    Point InsertionPoint(IContainer destination) {
        var layer = workspace.ActiveLayer;
        var size = layer.Overlay.Bounds.Size;
        var space = layer.ChildSpace(destination);
        if (!space.TryInvert(out var inverse))
            return default;
        // Start near the center of the desktop, or at the nested container's origin.
        var start = ReferenceEquals(destination, Root)
            ? new Point(Math.Round(size.Width * 0.4), Math.Round(size.Height * 0.35))
            : default(Point).Transform(space);
        int step = destination.Children.Count % 6;
        return new Point(Math.Clamp(start.X + step * 24, 0, Math.Floor(size.Width * 0.8)),
            Math.Clamp(start.Y + step * 40, 0, Math.Floor(size.Height * 0.85))).Transform(inverse);
    }

    void Position(IContainer destination, Element child, Point position) {
        var layout = destination.Arrangement;
        Registry[layout].PositionChild(layout, child, position);
    }

    bool BelongsToDocument(Element element) {
        while (element.Parent is Element parent)
            element = parent;
        return element == Root;
    }

    // Index denotes a gap in the destination *before* removing the dragged items.
    internal bool CanMove(IContainer destination, int index) {
        if (index < 0 || index > destination.Children.Count || !CanDelete || !BelongsToDocument((Element)destination))
            return false;
        if (destination != Selection[0].Parent) {
            for (Element? ancestor = (Element)destination; ancestor != null; ancestor = ancestor.Parent as Element) {
                if (Selection.Contains(ancestor))
                    return false;
            }
            return true;
        }
        int first = int.MaxValue, last = -1;
        foreach (var item in Selection) {
            int i = destination.Children.IndexOf(item);
            first = Math.Min(first, i);
            last = Math.Max(last, i);
        }
        return index < first || index > last + 1 || last - first + 1 != Selection.Count;
    }

    internal void Move(IContainer destination, int index) {
        if (!CanMove(destination, index))
            return;
        workspace.CancelGesture();
        var source = Selection[0].Parent!.Children;
        var items = Selection.OrderBy(source.IndexOf).ToArray();
        if (source == destination.Children) {
            // Move towards the gap, nearest first. Never detach a sibling: its
            // placements in inactive layouts and its live views must survive.
            int split = Array.FindIndex(items, item => source.IndexOf(item) >= index);
            if (split == -1)
                split = items.Length;
            workspace.EditStructure(() => {
                for (int i = split - 1; i >= 0; i--)
                    MoveTo(i);
                for (int i = split; i < items.Length; i++)
                    MoveTo(i);
            });
            void MoveTo(int i) {
                int old = source.IndexOf(items[i]);
                int target = index - split + i;
                if (old != target)
                    source.Move(old, target);
            }
            return;
        }

        var layer = workspace.ActiveLayer;
        var hasSpace = layer.ChildSpace(destination).TryInvert(out var toDestination);
        bool clampToContainer = !ReferenceEquals(destination, Root);
        var destSize = clampToContainer ? layer.ChildViewportSize(destination) : default;
        var positions = new Point[items.Length];
        for (int i = 0; i < items.Length; i++) {
            var item = items[i];
            var pos = hasSpace ? layer.Origin(item).Transform(toDestination) : new Point(i * 24, i * 24);
            if (clampToContainer && hasSpace) {
                var itemSize = layer.HostSize(item);
                double maxX = destSize.Width > 0 ? Math.Max(0, destSize.Width - itemSize.Width) : double.PositiveInfinity;
                double maxY = destSize.Height > 0 ? Math.Max(0, destSize.Height - itemSize.Height) : double.PositiveInfinity;
                bool outOfBounds = pos.X < 0 || pos.Y < 0 ||
                    (destSize.Width > 0 && pos.X >= destSize.Width) ||
                    (destSize.Height > 0 && pos.Y >= destSize.Height);
                if (outOfBounds) {
                    pos = new Point(
                        Math.Clamp(pos.X + (pos.X < 0 ? i * 16 : 0), 0, maxX),
                        Math.Clamp(pos.Y + (pos.Y < 0 ? i * 16 : 0), 0, maxY));
                }
            }
            positions[i] = pos;
        }
        workspace.EditStructure(() => {
            for (int i = 0; i < items.Length; i++) {
                var item = items[i];
                source.Remove(item);
                destination.Children.Insert(index + i, item);
                Position(destination, item, positions[i]);
            }
        }, items);
    }
}
