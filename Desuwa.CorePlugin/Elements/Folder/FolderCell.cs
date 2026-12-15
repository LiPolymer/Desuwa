using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Desuwa.CorePlugin.Sources.Directory;
using Desuwa.CorePlugin.Sources.Files;
using FluentAvalonia.UI.Controls;

namespace Desuwa.CorePlugin.Elements.Folder;

// A single hit surface: gestures, keyboard focus and drag capture belong to FolderView.
internal sealed class FolderCell : Control {
    static readonly IBrush HitSurface = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    static readonly IEffect Shadow = new DropShadowEffect { BlurRadius = 3, OffsetX = 0, OffsetY = 1 }.ToImmutable();
    static readonly Pen DesktopEdge = new(Brushes.White, 1);
    static readonly Pen DesktopFocus = new(Brushes.White, 1, DashStyle.Dash);
    static readonly string[] SizeUnits = ["KB", "MB", "GB", "TB", "PB", "EB"];
    static readonly Pen BadgeEdge = new(Brushes.SlateGray, .8);
    // Cells paint directly to keep the virtualization tree small. These three
    // layouts use the exact bundled font and FASymbols used by FASymbolIcon.
    static readonly Typeface SymbolTypeface = new(new FontFamily("avares://FluentAvalonia/Fonts#Symbols"));
    static readonly Lazy<TextLayout> FileGlyph = new(() => Symbol(FASymbol.Document, Brushes.SlateGray));
    static readonly Lazy<TextLayout> FolderGlyph = new(() => Symbol(FASymbol.FolderFilled, Brushes.Goldenrod));
    static readonly Lazy<TextLayout> ShortcutGlyph = new(() => Symbol(FASymbol.Forward, Brushes.RoyalBlue, 12));

    readonly FileIcons _icons;
    readonly Action _iconReady;
    FileIcons.Request? _request;
    DirectoryEntry? _entry;
    FolderViewMode _mode;
    int _iconSize;
    (double Name, double Modified, double Type, double Size) _columns;
    bool _selected, _focused, _dropTarget;
    string _date = "", _size = "", _description = "";
    TextLayout? _nameLayout, _dateLayout, _typeLayout, _sizeLayout;
    Pen? _accent, _focus;

    static FolderCell() => AffectsRender<FolderCell>(IsPointerOverProperty);

    internal FolderCell(FileIcons icons) {
        _icons = icons;
        _iconReady = InvalidateCell;
        ClipToBounds = true;
        Avalonia.Media.RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.HighQuality);
        AutomationProperties.SetControlTypeOverride(this, AutomationControlType.ListItem);
        ActualThemeVariantChanged += (_, _) => ResetTheme();
        ResourcesChanged += (_, _) => ResetTheme();
    }

    void InvalidateCell() {
        InvalidateVisual();
        Desuwa.Framework.Runtime.ElementHost.GetContext(this)?.InvalidatePresentation();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new ControlAutomationPeer(this);

    internal void Bind(DirectoryEntry entry, FolderViewMode mode, int iconSize, IReadOnlyList<double> widths) {
        if (mode == FolderViewMode.Details) {
            var columns = (widths[0], widths[1], widths[2], widths[3]);
            if (_columns != columns) {
                _columns = columns;
                InvalidateVisual();
            }
        }
        if (_entry == entry && _mode == mode && _iconSize == iconSize)
            return;

        if (_entry != entry) {
            CloseTip();
            _date = entry.Modified.ToString("g");
            _size = entry.IsDirectory ? "" : FormatSize(entry.Length);
            var size = entry.IsDirectory ? "" : $"\n大小：{_size}";
            ToolTip.SetTip(this, $"{entry.Path}\n类型：{entry.TypeName}{size}\n修改日期：{_date}");
            AutomationProperties.SetName(this, entry.Name);
            AutomationProperties.SetItemType(this, entry.TypeName);
        }
        _entry = entry;
        _mode = mode;
        _iconSize = iconSize;
        _description = mode == FolderViewMode.Content && !entry.IsDirectory
            ? $"{entry.TypeName}  ·  {_size}" : entry.TypeName;
        ReleaseIcon();
        ClearText();
        InvalidateMeasure();
        InvalidateVisual();
    }

    internal void SetState(bool selected, bool focused, bool dropTarget) {
        if ((_selected, _focused, _dropTarget) == (selected, focused, dropTarget))
            return;
        (_selected, _focused, _dropTarget) = (selected, focused, dropTarget);
        AutomationProperties.SetItemStatus(this, dropTarget ? "放置目标" : selected ? "已选中" : "");
        InvalidateCell();
    }

    internal void Release() {
        ReleaseIcon();
        ClearText();
        _entry = null;
        _date = _size = _description = "";
        CloseTip();
        ToolTip.SetTip(this, null);
        AutomationProperties.SetName(this, "");
        AutomationProperties.SetItemType(this, "");
        SetState(false, false, false);
        InvalidateVisual();
    }

    void CloseTip() {
        if (ToolTip.GetIsOpen(this))
            ToolTip.SetIsOpen(this, false);
    }

    void ResetTheme() {
        _accent = _focus = null;
        ClearText();
        InvalidateVisual();
    }

    void ClearText() {
        _nameLayout?.Dispose();
        _dateLayout?.Dispose();
        _typeLayout?.Dispose();
        _sizeLayout?.Dispose();
        _nameLayout = _dateLayout = _typeLayout = _sizeLayout = null;
    }

    void ReleaseIcon() {
        if (_request != null) {
            _icons.Release(_request, _iconReady);
            _request = null;
        }
    }

    // Measure is invalidated by a monitor scale change. Request physical pixels, not DIPs.
    protected override Size MeasureOverride(Size availableSize) {
        if (_entry is { } entry) {
            int pixels = (int)Math.Ceiling(_iconSize * LayoutHelper.GetLayoutScale(this));
            var key = new FileIcons.Key(entry.Path, entry.Modified, entry.Length, pixels, _iconSize <= 16, entry.IsDirectory);
            if (_request?.Key != key) {
                ReleaseIcon();
                _request = _icons.Acquire(key, _iconReady);
                InvalidateVisual();
            }
        }
        return default;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e) {
        ReleaseIcon();
        InvalidateMeasure();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context) {
        if (_entry is not { } entry)
            return;
        var bounds = new Rect(Bounds.Size);
        DrawState(context, bounds);
        var (width, height) = bounds.Size;
        if (_mode is FolderViewMode.Desktop or FolderViewMode.ExtraLargeIcons or FolderViewMode.LargeIcons or FolderViewMode.MediumIcons) {
            double y = Math.Max(0, Math.Floor((height - _iconSize - 38) / 2));
            DrawIcon(context, Math.Floor((width - _iconSize) / 2), y, entry.IsDirectory);
            var label = new Rect(4, y + _iconSize + 2, Math.Max(0, width - 8), 36);
            using var shadow = _mode == FolderViewMode.Desktop ? context.PushEffect(Shadow, label) : default;
            DrawLabel(context, ref _nameLayout, entry.Name, label.X, label.Y, label.Width, alignment: TextAlignment.Center);
        } else if (_mode is FolderViewMode.Tiles or FolderViewMode.Content) {
            bool content = _mode == FolderViewMode.Content;
            DrawIcon(context, 10, Math.Floor((height - _iconSize) / 2), entry.IsDirectory);
            double x = 22 + _iconSize, y = Math.Floor(height / 2) - (content ? 30 : 28);
            double textWidth = width - x - 10;
            DrawLabel(context, ref _nameLayout, entry.Name, x, y, textWidth, font: content ? 15 : 14);
            DrawLabel(context, ref _typeLayout, _description, x, y + (content ? 23 : 20), textWidth, true);
            if (content || entry.IsDirectory)
                DrawLabel(context, ref _dateLayout, _date, x, y + (content ? 43 : 38), textWidth, true);
            else
                DrawLabel(context, ref _sizeLayout, _size, x, y + 38, textWidth, true);
            if (content)
                context.FillRectangle(Resource("CardStrokeColorDefaultBrush", Brushes.LightGray), new Rect(10, height - 1, Math.Max(0, width - 20), 1));
        } else {
            double y = Math.Floor((height - 18) / 2);
            double nameWidth = _mode == FolderViewMode.Details ? _columns.Name : width;
            using (context.PushClip(new Rect(0, 0, nameWidth, height))) {
                DrawIcon(context, 8, Math.Floor((height - _iconSize) / 2), entry.IsDirectory);
                DrawLabel(context, ref _nameLayout, entry.Name, 32, y, nameWidth - 40);
            }
            if (_mode == FolderViewMode.Details) {
                double x = nameWidth + 8;
                DrawLabel(context, ref _dateLayout, _date, x, y, _columns.Modified - 16, true);
                x += _columns.Modified;
                DrawLabel(context, ref _typeLayout, _description, x, y, _columns.Type - 16, true);
                x += _columns.Type;
                DrawLabel(context, ref _sizeLayout, _size, x, y, _columns.Size - 16, true, alignment: TextAlignment.Right);
            }
        }
    }

    void DrawState(DrawingContext context, Rect bounds) {
        // One alpha step keeps the entire tile interactive on the layered desktop window.
        context.FillRectangle(HitSurface, bounds);
        bool desktop = _mode == FolderViewMode.Desktop;
        if (_selected || _dropTarget || IsPointerOver) {
            _accent ??= new Pen(Resource("AccentFillColorDefaultBrush", Brushes.DodgerBlue), 2);
            double opacity = _dropTarget ? .36 : _selected ? (IsPointerOver ? .29 : .21) : .1;
            using (context.PushOpacity(opacity))
                context.FillRectangle(desktop && !_selected && !_dropTarget ? Brushes.White : _accent.Brush!, bounds.Deflate(1), 4);
            if (_dropTarget)
                context.DrawRectangle(null, _accent, bounds.Deflate(1), 4, 4);
            else if (desktop) {
                using var edge = context.PushOpacity(_selected ? .65 : .35);
                context.DrawRectangle(null, DesktopEdge, bounds.Deflate(1.5), 4, 4);
            } else if (_selected) {
                context.FillRectangle(_accent.Brush!, new Rect(1, 6, 3, Math.Max(0, bounds.Height - 12)), 1.5f);
            }
        }
        if (_focused) {
            var pen = desktop ? DesktopFocus : (_focus ??= new Pen(Resource("TextFillColorPrimaryBrush", Brushes.Black), 1, DashStyle.Dash));
            context.DrawRectangle(null, pen, bounds.Deflate(2.5), 3, 3);
        }
    }

    void DrawIcon(DrawingContext context, double x, double y, bool directory) {
        if (_request?.Image is { } image) {
            var size = image.PixelSize;
            double scale = (double)_iconSize / Math.Max(size.Width, size.Height);
            double w = scale * size.Width, h = scale * size.Height;
            context.DrawImage(image, new Rect(x + (_iconSize - w) / 2, y + (_iconSize - h) / 2, w, h));
        } else {
            double scale = _iconSize / 16d;
            using var transform = context.PushTransform(new Matrix(scale, 0, 0, scale, x, y));
            DrawSymbol(context, (directory ? FolderGlyph : FileGlyph).Value);
        }
        if (_request?.IsShortcut == true) {
            double side = Math.Clamp(Math.Round(_iconSize / 3d), 8, 32);
            using var transform = context.PushTransform(new Matrix(side / 16, 0, 0, side / 16, x, y + _iconSize - side));
            context.DrawRectangle(Brushes.White, BadgeEdge, new Rect(.5, .5, 15, 15), 2, 2);
            DrawSymbol(context, ShortcutGlyph.Value);
        }
    }

    static TextLayout Symbol(FASymbol symbol, IBrush brush, double size = 16) =>
        new(char.ConvertFromUtf32((int)symbol), SymbolTypeface, size, brush);

    static void DrawSymbol(DrawingContext context, TextLayout glyph) =>
        glyph.Draw(context, new Point((16 - glyph.Width) / 2, (16 - glyph.Height) / 2));

    void DrawLabel(DrawingContext context, ref TextLayout? layout, string text, double x, double y, double width,
        bool secondary = false, double font = 13, TextAlignment alignment = TextAlignment.Left) {
        if (width < font || text.Length == 0)
            return;
        if (layout == null || layout.MaxWidth != width) {
            layout?.Dispose();
            bool wrap = alignment == TextAlignment.Center;
            var brush = _mode == FolderViewMode.Desktop ? Brushes.White : secondary
                ? Resource("TextFillColorSecondaryBrush", Brushes.Gray) : Resource("TextFillColorPrimaryBrush", Brushes.Black);
            var weight = !secondary && _mode == FolderViewMode.Content ? FontWeight.SemiBold : FontWeight.Normal;
            var face = new Typeface(TextElement.GetFontFamily(this), weight: weight);
            layout = new TextLayout(text, face, font, brush, alignment, wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
                TextTrimming.CharacterEllipsis, maxWidth: width, lineHeight: font > 13 ? 20 : 18, maxLines: wrap ? 2 : 1);
        }
        layout.Draw(context, new Point(x, y));
    }

    IBrush Resource(string key, IBrush fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) && value is IBrush brush ? brush : fallback;

    static string FormatSize(long length) {
        if (length < 1024)
            return $"{length} 字节";
        double size = length / 1024d;
        int unit = 0;
        while (size >= 1024) {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {SizeUnits[unit]}";
    }
}
