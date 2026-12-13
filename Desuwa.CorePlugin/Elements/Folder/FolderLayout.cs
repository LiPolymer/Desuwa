using Avalonia;
using Avalonia.Input;

namespace Desuwa.CorePlugin.Elements.Folder;

// Regular layouts use arithmetic addressing. Only a manually positioned desktop
// needs a spatial index; scrolling never walks the directory.
internal sealed class FolderLayout {
    readonly Dictionary<(int X, int Y), int> _slots = [];
    Point[]? _points;
    int _count, _rows, _columns;
    public Size Cell { get; private set; }
    public Size Extent { get; private set; }
    public int IconSize { get; private set; }
    public bool VerticalFlow { get; private set; }

    public void Update(FolderViewElement model, FolderItems items, Size viewport) {
        var mode = model.Mode;
        var width = Math.Max(1, viewport.Width);
        var height = Math.Max(1, viewport.Height);
        IconSize = mode switch {
            FolderViewMode.Desktop => model.IconSize,
            FolderViewMode.ExtraLargeIcons => 192,
            FolderViewMode.LargeIcons => 96,
            FolderViewMode.MediumIcons or FolderViewMode.Tiles => 48,
            FolderViewMode.Content => 56,
            _ => 16
        };
        VerticalFlow = mode is FolderViewMode.Desktop or FolderViewMode.List;
        Cell = mode switch {
            FolderViewMode.Details => new Size(Math.Max(width, model.ColumnWidths.Sum()), 32),
            FolderViewMode.List or FolderViewMode.SmallIcons => new Size(Math.Min(200, width), 32),
            FolderViewMode.Tiles => new Size(width / Math.Max(1, (int)(width / 232)), 72),
            FolderViewMode.Content => new Size(width, 84),
            _ => new Size(Math.Max(96, IconSize + 32), IconSize + 52)
        };
        _count = items.Count;
        if (VerticalFlow) {
            _rows = Math.Max(1, (int)(height / Cell.Height));
            _columns = (_count + _rows - 1) / _rows;
        } else {
            _columns = Math.Max(1, (int)(width / Cell.Width));
            _rows = (_count + _columns - 1) / _columns;
        }
        _slots.Clear();
        _points = null;
        double right = width, bottom = height;
        if (mode == FolderViewMode.Desktop && model.Sort == FolderSort.Manual && !model.AutoArrange &&
            model.Positions.Count > 0 && _count > 0) {
            _points = new Point[_count];
            // Explicit positions win before filling unused cells. Keep every
            // unaffected item's original slot even if a drag leaves a hole.
            var assigned = new bool[_count];
            foreach (var (key, position) in model.Positions) {
                var index = items.IndexOf(key);
                if (index < 0 || !_slots.TryAdd(Bucket(position), index))
                    continue;
                _points[index] = model.SnapToGrid ? Align(position) : position;
                assigned[index] = true;
            }
            for (int i = 0; i < _count; i++) {
                if (!assigned[i] && _slots.TryAdd(Slot(i), i)) {
                    _points[i] = Origin(i);
                    assigned[i] = true;
                }
            }
            int empty = 0;
            for (int i = 0; i < _count; i++) {
                if (!assigned[i]) {
                    while (!_slots.TryAdd(Slot(empty), i))
                        empty++;
                    _points[i] = Origin(empty++);
                }
                right = Math.Max(right, _points[i].X + Cell.Width);
                bottom = Math.Max(bottom, _points[i].Y + Cell.Height);
            }
        } else {
            right = Math.Max(right, _columns * Cell.Width);
            bottom = Math.Max(bottom, _rows * Cell.Height);
        }
        Extent = new Size(right, bottom);
    }

    (int X, int Y) Slot(int i) => VerticalFlow ? (i / _rows, i % _rows) : (i % _columns, i / _columns);
    (int X, int Y) Bucket(Point p) => ((int)Math.Round(p.X / Cell.Width), (int)Math.Round(p.Y / Cell.Height));
    public Point Align(Point p) {
        var (x, y) = Bucket(p);
        return new Point(x * Cell.Width, y * Cell.Height);
    }
    Point Origin(int index) {
        var (x, y) = Slot(index);
        return new Point(x * Cell.Width, y * Cell.Height);
    }
    public Rect Bounds(int index) => new(_points?[index] ?? Origin(index), Cell);

    public void Query(Rect region, List<int> result) {
        result.Clear();
        if (_count == 0)
            return;
        int extra = _points == null ? 0 : 1;
        int left = Math.Max(0, (int)Math.Floor(region.Left / Cell.Width) - extra);
        int top = Math.Max(0, (int)Math.Floor(region.Top / Cell.Height) - extra);
        int right = (int)Math.Ceiling(region.Right / Cell.Width) + extra;
        int bottom = (int)Math.Ceiling(region.Bottom / Cell.Height) + extra;
        if (_points == null) {
            right = Math.Min(_columns, right);
            bottom = Math.Min(_rows, bottom);
        }
        for (int y = top; y < bottom; y++) {
            for (int x = left; x < right; x++) {
                if (_points != null) {
                    if (_slots.TryGetValue((x, y), out int slot) && Bounds(slot).Intersects(region))
                        result.Add(slot);
                } else {
                    int index = VerticalFlow ? x * _rows + y : y * _columns + x;
                    if (index < _count)
                        result.Add(index);
                }
            }
        }
    }

    public int Neighbor(int index, Key key) {
        if (index < 0 || key == Key.Home)
            return 0;
        if (key == Key.End)
            return _count - 1;
        if (_points == null) {
            int delta = key switch {
                Key.Left => VerticalFlow ? -_rows : -1,
                Key.Right => VerticalFlow ? _rows : 1,
                Key.Up => VerticalFlow ? -1 : -_columns,
                _ => VerticalFlow ? 1 : _columns
            };
            return Math.Clamp(index + delta, 0, _count - 1);
        }
        // Prefer the same row/column, then the nearest icon in that direction.
        int best = index;
        double distance = double.PositiveInfinity;
        for (int i = 0; i < _count; i++) {
            var d = _points[i] - _points[index];
            double along = key switch { Key.Left => -d.X, Key.Right => d.X, Key.Up => -d.Y, _ => d.Y };
            double across = key is Key.Left or Key.Right ? d.Y : d.X;
            double score = along * along + 4 * across * across;
            if (along > 0 && score < distance) {
                best = i;
                distance = score;
            }
        }
        return best;
    }

    public void Move(FolderViewElement model, FolderItems items, HashSet<string> selected, Vector delta) {
        var first = selected.Select(items.IndexOf).Min();
        var start = Bounds(first).Position;
        if (model.SnapToGrid)
            delta = Align(start + delta) - start;
        foreach (var key in selected) {
            var position = Bounds(items.IndexOf(key)).Position;
            delta = new Vector(Math.Max(-position.X, delta.X), Math.Max(-position.Y, delta.Y));
        }
        if (delta == default)
            return;
        var next = new Dictionary<string, Point>(model.Positions, StringComparer.Ordinal);
        // A move onto an occupied slot displaces the occupant, never the dragged item.
        foreach (var key in selected) {
            var target = Bounds(items.IndexOf(key)).Position + delta;
            if (_slots.TryGetValue(Bucket(target), out int occupied) && !selected.Contains(items[occupied]))
                next.Remove(items[occupied]);
            next[key] = target;
        }
        model.Positions = next;
    }
}
