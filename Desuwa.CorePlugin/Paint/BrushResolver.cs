using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desuwa.Framework.Assets;

namespace Desuwa.CorePlugin.Paint;

/// <summary>
/// Resolves one paint slot into a reusable Avalonia brush. Keep one resolver per slot on the UI
/// thread and dispose it when the slot is removed. The returned brush belongs to the resolver.
/// </summary>
public sealed class BrushResolver : IDisposable {
    BrushSpec? _requested;
    BrushSpec? _preview;
    BrushSpec? _value;
    Brush? _brush;
    Size _size;

    public IServiceProvider? Services {
        get;
        set {
            if (ReferenceEquals(field, value))
                return;
            field = value;
            if (_value is ImageSpec { Source: FileReference.Managed })
                Resolve(null, default);
        }
    }

    public bool ImageFailed => _value is ImageSpec { Source: not null } && _brush == null;

    /// <summary>
    /// Resolve again when the specification or the image target size in DIPs changes.
    /// Acrylic needs a visual layer; plain brush consumers receive its fallback color.
    /// </summary>
    public IBrush? Resolve(BrushSpec? value, Size targetSize) {
        // A driver can publish a new effective value on every frame of a gesture.
        // Keep it as the restore target without replacing the gesture's preview.
        if (_preview != null && (_preview.GetType() != value?.GetType() ||
            _preview is ImageSpec image && value is ImageSpec next && image.Source != next.Source))
            _preview = null;
        _requested = value;
        return ResolveCurrent(_preview ?? value, targetSize);
    }

    // A gesture only moves stops, coordinates or image transforms. Reusing
    // the same brush updates this visual's slot, never its model or mirrors.
    internal void Preview(BrushSpec? value) {
        if (value != null && value.GetType() != _requested?.GetType())
            return;
        _preview = value;
        ResolveCurrent(value ?? _requested, _size);
    }

    IBrush? ResolveCurrent(BrushSpec? value, Size targetSize) {
        if (_value == value && (value is not ImageSpec || _size == targetSize))
            return _brush;

        if (_value is ImageSpec previous && (value is not ImageSpec next || previous.Source != next.Source))
            ReleaseImage();

        _brush = value switch {
            null => null,
            SolidSpec solid => Solid(solid.Color),
            AcrylicSpec acrylic => Solid(acrylic.Fallback),
            LinearSpec linear => Linear(linear),
            RadialSpec radial => Radial(radial),
            ImageSpec image => Image(image, targetSize),
            _ => throw new NotSupportedException($"Unsupported brush type: {value.GetType().Name}")
        };
        if (_brush != null) {
            _brush.Opacity = value!.Opacity;
            if (_brush is GradientBrush gradient && value is GradientSpec spec &&
                (_value is not GradientSpec old || old.GetType() != spec.GetType() || old.Stops != spec.Stops))
                UpdateStops(gradient.GradientStops, spec);
        }
        _value = value;
        _size = targetSize;
        return _brush;
    }

    SolidColorBrush Solid(Color color) {
        var brush = _brush as SolidColorBrush ?? new SolidColorBrush();
        brush.Color = color;
        return brush;
    }

    LinearGradientBrush Linear(LinearSpec spec) {
        var brush = _brush as LinearGradientBrush ?? new LinearGradientBrush();
        brush.StartPoint = new RelativePoint(spec.Start, RelativeUnit.Relative);
        brush.EndPoint = new RelativePoint(spec.End, RelativeUnit.Relative);
        return brush;
    }

    RadialGradientBrush Radial(RadialSpec spec) {
        var brush = _brush as RadialGradientBrush ?? new RadialGradientBrush();
        brush.Center = new RelativePoint(spec.Center, RelativeUnit.Relative);
        brush.GradientOrigin = new RelativePoint(spec.Origin, RelativeUnit.Relative);
        brush.RadiusX = new RelativeScalar(spec.RadiusX, RelativeUnit.Relative);
        brush.RadiusY = new RelativeScalar(spec.RadiusY, RelativeUnit.Relative);
        return brush;
    }

    static void UpdateStops(GradientStops stops, GradientSpec spec) {
        while (stops.Count > spec.Stops.Length)
            stops.RemoveAt(stops.Count - 1);
        for (int i = 0; i < spec.Stops.Length; i++) {
            var stop = spec.Stops[i];
            if (i == stops.Count)
                stops.Add(new GradientStop(stop.Color, stop.Offset));
            else {
                stops[i].Color = stop.Color;
                stops[i].Offset = stop.Offset;
            }
        }
    }

    ImageBrush? Image(ImageSpec spec, Size target) {
        ImageBrush? brush;
        if (_value is ImageSpec previous && previous.Source == spec.Source) {
            // Remember unsuccessful loads too: a pan or resize must not retry the file.
            brush = _brush as ImageBrush;
        } else {
            var path = spec.Source.Resolve(Services);
            if (string.IsNullOrWhiteSpace(path))
                return null;
            try {
                using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                brush = new ImageBrush(new Bitmap(stream)) { Stretch = Stretch.Fill };
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) {
                return null;
            }
        }

        if (brush?.Source is Bitmap bitmap && target.Width > 0 && target.Height > 0) {
            // Place the full, uncut image. Transforming a fitted ImageBrush would pan a tile
            // already cropped to the viewport, exposing empty edges in UniformToFill mode.
            var fitted = spec.Stretch.CalculateSize(target, bitmap.Size);
            double width = fitted.Width / target.Width;
            double height = fitted.Height / target.Height;
            double x = spec.AlignmentX switch { AlignmentX.Left => 0, AlignmentX.Right => 1 - width, _ => (1 - width) / 2 };
            double y = spec.AlignmentY switch { AlignmentY.Top => 0, AlignmentY.Bottom => 1 - height, _ => (1 - height) / 2 };
            brush.DestinationRect = new RelativeRect(
                (x - .5) * spec.Zoom + .5 + spec.OffsetX, (y - .5) * spec.Zoom + .5 + spec.OffsetY,
                width * spec.Zoom, height * spec.Zoom, RelativeUnit.Relative);
        }
        return brush;
    }

    void ReleaseImage() {
        if (_brush is ImageBrush { Source: Bitmap bitmap } image) {
            image.Source = null;
            bitmap.Dispose();
        }
    }

    public void Dispose() => Resolve(null, default);
}
