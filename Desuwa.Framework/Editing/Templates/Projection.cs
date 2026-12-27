using System.Text;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

internal readonly record struct Atom(
    int Start,
    int Length,
    string Label,
    TemplateTokenTone Tone = TemplateTokenTone.Accent,
    string? Detail = null,
    int EditableStart = -1,
    int EditableLength = 0,
    bool PreserveRawOnCopy = false,
    string? Description = null) {
    public int End => Start + Length;
    public bool IsEditable =>
        EditableStart >= Start && EditableLength >= 0 && EditableStart + EditableLength <= End;
}

// All indices are UTF-16 offsets into the unmodified source, including during edits.
internal sealed class Projection(string source, IReadOnlyList<Atom> atoms) {
    public string Source { get; } = source;
    public IReadOnlyList<Atom> Atoms { get; } = atoms;

    // First atom whose end is strictly after offset.
    public int Next(int offset) {
        int lo = 0, hi = Atoms.Count;
        while (lo < hi) {
            int mid = lo + (hi - lo) / 2;
            if (Atoms[mid].End <= offset) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    public Atom? At(int offset) {
        int i = Next(offset);
        return i < Atoms.Count && Atoms[i].Start <= offset ? Atoms[i] : null;
    }

    public int Snap(int offset, int direction) {
        if (At(offset) is not { } atom || atom.Start == offset) return offset;
        return direction < 0 || direction == 0 && offset - atom.Start < atom.End - offset ? atom.Start : atom.End;
    }

    public string Display(int start, int end, Func<Atom, string> render) {
        var result = new StringBuilder();
        int pos = start;
        for (int i = Next(start); i < Atoms.Count && Atoms[i].Start < end; i++) {
            var atom = Atoms[i];
            result.Append(Source, pos, atom.Start - pos).Append(render(atom));
            pos = atom.End;
        }
        return result.Append(Source, pos, end - pos).ToString();
    }
}
