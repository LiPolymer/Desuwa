using Avalonia;
using Avalonia.Input;
using Desuwa.CorePlugin.Controls;
using Desuwa.Framework.Editing;

namespace Desuwa.CorePlugin.Elements.Pattern;

internal sealed class PatternGizmo() : InteriorGizmo<PatternElement, PatternView>(1) {
    protected override void ClearPreview() => View.PreviewPitch = null;

    protected override void PlaceGrips(Rect rect) {
        // Compress the scale for small slots; all pitches stay reachable without crossing a resize grip.
        var pitch = View.PreviewPitch ?? Model.Pitch;
        Position(0, new Point(rect.Width / 4 + pitch * Scale(rect), rect.Height / 4),
            "水平拖动调整图案间距 · Shift 按 4 DIP 吸附");
    }

    static double Scale(Rect rect) => Math.Min(1, rect.Width / (2 * PatternElement.MaxPitch));

    protected override IGizmoGesture BeginDrag(int index, Point origin, Matrix inverse) =>
        new Drag(this, origin, inverse, DrawingRect, Model.Pitch);

    sealed class Drag(PatternGizmo owner, Point start, Matrix inverse, Rect rect, double original) : IGizmoGesture {
        bool _stale;

        public void Update(GizmoPointer pointer) {
            if (_stale || (pointer.Position == start && owner.View.PreviewPitch == null))
                return;
            if (owner.Model.Pitch != original || owner.DrawingRect != rect) {
                _stale = true;
                Cancel();
                return;
            }

            var delta = pointer.Position.Transform(inverse).X - start.Transform(inverse).X;
            var pitch = original + delta / Scale(rect);
            if (pointer.Modifiers.HasFlag(KeyModifiers.Shift))
                pitch = Math.Round(pitch / 4) * 4;
            pitch = Math.Clamp(pitch, PatternElement.MinPitch, PatternElement.MaxPitch);
            owner.View.PreviewPitch = pitch;
            owner.Refresh();
            owner.Readout.Show($"间距 {pitch:0.#} DIP", null, pointer.Position, owner.Context.OverlaySize);
        }

        public void Complete(GizmoPointer pointer) {
            Update(pointer);
            if (!_stale && owner.View.PreviewPitch is { } pitch)
                owner.Model.Pitch = pitch;
            Cancel();
        }

        public void Cancel() {
            owner.Readout.Hide();
            owner.ClearPreview();
            owner.Refresh();
        }
    }
}
