using Desuwa.CorePlugin.Sources.Directory;

namespace Desuwa.CorePlugin.Elements.Folder;

// A key survives a rename. No view, selection or saved position relies on a row number.
internal sealed class FolderItems {
    readonly List<string> _keys = [];
    readonly Dictionary<string, int> _indices = new(StringComparer.Ordinal);
    IReadOnlyDictionary<string, DirectoryEntry> _entries = System.Collections.ObjectModel.ReadOnlyDictionary<string, DirectoryEntry>.Empty;
    readonly List<string> _arrival = [];
    public int Count => _keys.Count;
    public string this[int index] => _keys[index];
    public DirectoryEntry Entry(int index) => _entries[_keys[index]];
    public int IndexOf(string? key) => key is null ? -1 : _indices.GetValueOrDefault(key, -1);
    public bool Contains(string key) => _indices.ContainsKey(key);

    public void Clear() {
        _keys.Clear();
        _indices.Clear();
        _arrival.Clear();
        _entries = System.Collections.ObjectModel.ReadOnlyDictionary<string, DirectoryEntry>.Empty;
    }

    public void Refresh(FolderViewElement model, DirectorySnapshot? snapshot = null) {
        if (snapshot != null) {
            _arrival.RemoveAll(key => !snapshot.Entries.ContainsKey(key));
            foreach (var key in snapshot.Entries.Keys) {
                if (!_entries.ContainsKey(key))
                    _arrival.Add(key);
            }
            _entries = snapshot.Entries;
        }
        _indices.Clear();
        _keys.Clear();
        if (model.Sort == FolderSort.Manual) {
            foreach (var key in model.Order) {
                if (_entries.ContainsKey(key) && _indices.TryAdd(key, _keys.Count))
                    _keys.Add(key);
            }
            foreach (var key in _arrival) {
                if (_indices.TryAdd(key, _keys.Count))
                    _keys.Add(key);
            }
            return;
        }
        _keys.AddRange(_entries.Keys);
        _keys.Sort((a, b) => {
            var left = _entries[a];
            var right = _entries[b];
            if (left.IsDirectory != right.IsDirectory)
                return left.IsDirectory ? -1 : 1;
            int result = model.Sort switch {
                FolderSort.Modified => left.Modified.CompareTo(right.Modified),
                FolderSort.Type => StringComparer.CurrentCultureIgnoreCase.Compare(left.TypeName, right.TypeName),
                FolderSort.Size => left.Length.CompareTo(right.Length),
                _ => 0
            };
            if (result == 0)
                result = StringComparer.CurrentCultureIgnoreCase.Compare(left.Name, right.Name);
            return model.Descending ? -result : result;
        });
        for (int i = 0; i < _keys.Count; i++)
            _indices.Add(_keys[i], i);
    }

    public string[] Paths(HashSet<string> selected) => selected.Select(key => _entries[key].Path).ToArray();

    public void Reorder(FolderViewElement model, HashSet<string> selected, int gap) {
        var order = new List<string>(_keys.Count);
        for (int i = 0; i < gap; i++) {
            if (!selected.Contains(_keys[i]))
                order.Add(_keys[i]);
        }
        foreach (var key in _keys) {
            if (selected.Contains(key))
                order.Add(key);
        }
        for (int i = gap; i < Count; i++) {
            if (!selected.Contains(_keys[i]))
                order.Add(_keys[i]);
        }
        if (!order.SequenceEqual(_keys))
            model.Order = order;
    }
}
