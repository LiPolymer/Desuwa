using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.CorePlugin.Sources.Files;

namespace Desuwa.CorePlugin.Elements.Folder;

internal sealed partial class FolderView {
    readonly Border _marker = new() {
        IsHitTestVisible = false, BorderBrush = Brushes.DodgerBlue,
        BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(3), ZIndex = 1
    };
    HashSet<string>? _dragging;
    string[]? _incoming;

    void AttachDrop() {
        DragDrop.SetAllowDrop(_canvas, true);
        DragDrop.AddDragEnterHandler(_canvas, Over);
        DragDrop.AddDragOverHandler(_canvas, Over);
        DragDrop.AddDragLeaveHandler(_canvas, (_, _) => ClearDrop());
        DragDrop.AddDropHandler(_canvas, Drop);
    }

    async void BeginFileDrag(PointerPressedEventArgs press) {
        if (_dragging != null || TopLevel.GetTopLevel(this) is not { } owner)
            return;
        var drag = _dragging = new HashSet<string>(_selected, StringComparer.Ordinal);
        var files = new List<IStorageItem>(drag.Count);
        try {
            foreach (var key in drag) {
                var index = _items.IndexOf(key);
                if (index < 0)
                    return;
                var entry = _items.Entry(index);
                var uri = new Uri(entry.Path);
                IStorageItem? file = entry.IsDirectory
                    ? await owner.StorageProvider.TryGetFolderFromPathAsync(uri)
                    : await owner.StorageProvider.TryGetFileFromPathAsync(uri);
                if (file == null)
                    return;
                files.Add(file);
                if (!_mounted || _dragging != drag)
                    return;
            }
            // Avalonia owns the transfer from this call through the end of the OLE drag.
            var data = new DataTransfer();
            foreach (var file in files)
                data.Add(DataTransferItem.CreateFile(file));
            await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move | DragDropEffects.Copy | DragDropEffects.Link);
        } catch (Exception ex) when (FileError(ex)) {
            Error(ex.Message);
        } finally {
            foreach (var file in files)
                file.Dispose();
            _dragging = null;
            ClearDrop();
        }
    }

    void ClearDrop() {
        _incoming = null;
        if (_marker.Parent != null)
            _canvas.Children.Remove(_marker);
        if (_dropTarget != null) {
            _dropTarget = null;
            UpdateSelection();
        }
    }

    static string[] ReadPaths(IDataTransfer data) {
        if (data.TryGetFiles() is not { } files)
            return [];
        var paths = new List<string>();
        foreach (var file in files) {
            if (file.TryGetLocalPath() is not { } path)
                return [];
            paths.Add(path);
        }
        return paths.ToArray();
    }

    bool FreeDesktop => _model.Mode == FolderViewMode.Desktop && !_model.AutoArrange;

    // A folder icon is a filesystem target. The rest of this view is a layout
    // target only for a drag that started here, never for an external file.
    DragDropEffects ResolveDrop(DragEventArgs e, out int hit, out string? folder) {
        hit = Hit(e.GetPosition(_canvas));
        folder = null;
        if (!_mounted || _feed == null || !OperatingSystem.IsWindows() || !e.DataTransfer.Contains(DataFormat.File))
            return DragDropEffects.None;
        if (hit >= 0 && _items.Entry(hit).IsDirectory && _dragging?.Contains(_items[hit]) != true)
            folder = _items.Entry(hit).Path;
        if (folder == null && _dragging != null)
            return _model.Sort == FolderSort.Manual ? DragDropEffects.Move : DragDropEffects.None;
        folder ??= _feed.Path;
        _incoming ??= ReadPaths(e.DataTransfer);
        if (_incoming.Length == 0)
            return DragDropEffects.None;
        bool copy = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool move = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt) || (copy && move))
            return DragDropEffects.None;
        if (!copy && !move) {
            copy = !e.DragEffects.HasFlag(DragDropEffects.Move) ||
                !DirectoryWatcher.PathComparer.Equals(Path.GetPathRoot(_incoming[0]), Path.GetPathRoot(folder));
        }
        return e.DragEffects & (copy ? DragDropEffects.Copy : DragDropEffects.Move);
    }

    void Over(object? sender, DragEventArgs e) {
        e.Handled = true;
        try {
            var effect = ResolveDrop(e, out int hit, out var folder);
            e.DragEffects = effect;
            string? target = effect != DragDropEffects.None && folder != null && hit >= 0 && _items.Entry(hit).IsDirectory
                ? _items[hit] : null;
            if (_dropTarget != target) {
                _dropTarget = target;
                UpdateSelection();
            }
            if (effect == DragDropEffects.None || folder != null || _dragging == null) {
                if (_marker.Parent != null)
                    _canvas.Children.Remove(_marker);
                return;
            }
            var p = e.GetPosition(_canvas);
            var bounds = hit < 0 ? new Rect(p, _layout.Cell) : _layout.Bounds(hit);
            if (FreeDesktop) {
                int first = _items.IndexOf(_current);
                if (first < 0)
                    return;
                var position = _layout.Bounds(first).Position + (p - _origin);
                bounds = new Rect(_model.SnapToGrid ? _layout.Align(position) : position, _layout.Cell);
            } else if (hit >= 0) {
                bool after = After(hit, p);
                bounds = IsRow ? new Rect(bounds.X, after ? bounds.Bottom : bounds.Y, bounds.Width, 2)
                    : new Rect(after ? bounds.Right : bounds.X, bounds.Y, 2, bounds.Height);
            }
            Canvas.SetLeft(_marker, Math.Max(0, bounds.X));
            Canvas.SetTop(_marker, Math.Max(0, bounds.Y));
            _marker.Width = bounds.Width;
            _marker.Height = bounds.Height;
            if (_marker.Parent == null)
                _canvas.Children.Add(_marker);
        } catch (Exception ex) when (FileError(ex)) {
            e.DragEffects = DragDropEffects.None;
            ClearDrop();
            Error(ex.Message);
        }
    }

    bool IsRow => _layout.VerticalFlow || _model.Mode is FolderViewMode.Content or FolderViewMode.Details;
    bool After(int hit, Point point) {
        var center = _layout.Bounds(hit).Center;
        return IsRow ? point.Y >= center.Y : point.X >= center.X;
    }

    void Drop(object? sender, DragEventArgs e) {
        e.Handled = true;
        try {
            var effect = ResolveDrop(e, out var hit, out var folder);
            if (!OperatingSystem.IsWindows() || effect == DragDropEffects.None || TopLevel.GetTopLevel(this) is not { } owner)
                return;
            if (folder != null) {
                ShellFiles.Transfer(owner, _incoming!, folder, effect);
            } else if (_dragging is { } selected && selected.All(_items.Contains)) {
                var point = e.GetPosition(_canvas);
                if (FreeDesktop)
                    _layout.Move(_model, _items, selected, point - _origin);
                else
                    _items.Reorder(_model, selected, hit < 0 ? _items.Count : hit + (After(hit, point) ? 1 : 0));
            }
        } catch (Exception ex) when (FileError(ex)) {
            Error(ex.Message);
        } finally {
            // The Shell operation already owns the move (or was canceled). Never
            // instruct the source application to delete the original a second time.
            e.DragEffects = DragDropEffects.None;
            ClearDrop();
        }
    }
}
