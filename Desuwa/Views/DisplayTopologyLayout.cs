using System;
using System.Collections.Generic;
using Avalonia;

namespace Desuwa.Views;

/// <summary>
/// Pure proportional spatial layout calculator that maps physical monitor bounds
/// into a UI container while preserving relative positions, aspect ratios, and visual gaps.
/// </summary>
internal static class DisplayTopologyLayout {
    internal const double DefaultTileInset = 4.0;
    const double FallbackWidth = 1920.0;
    const double FallbackHeight = 1080.0;

    internal static Rect[] Arrange(
        IReadOnlyList<Rect> physicalBounds,
        Size availableSize,
        double tileInset = DefaultTileInset) {
        int count = physicalBounds.Count;
        if (count == 0)
            return [];

        if (availableSize.Width <= 0 || availableSize.Height <= 0 ||
            !double.IsFinite(availableSize.Width) || !double.IsFinite(availableSize.Height)) {
            return new Rect[count];
        }

        var normalized = new Rect[count];
        double minX = double.PositiveInfinity;
        double minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity;
        double maxY = double.NegativeInfinity;

        for (int i = 0; i < count; i++) {
            var r = physicalBounds[i];
            double w = double.IsFinite(r.Width) && r.Width > 0 ? r.Width : FallbackWidth;
            double h = double.IsFinite(r.Height) && r.Height > 0 ? r.Height : FallbackHeight;
            double x = double.IsFinite(r.X) ? r.X : 0;
            double y = double.IsFinite(r.Y) ? r.Y : 0;
            normalized[i] = new Rect(x, y, w, h);

            if (x < minX) minX = x;
            if (y < minY) minY = y;
            if (x + w > maxX) maxX = x + w;
            if (y + h > maxY) maxY = y + h;
        }

        double totalW = Math.Max(1.0, maxX - minX);
        double totalH = Math.Max(1.0, maxY - minY);
        double scale = Math.Min(availableSize.Width / totalW, availableSize.Height / totalH);

        double contentW = totalW * scale;
        double contentH = totalH * scale;
        double offsetX = (availableSize.Width - contentW) * 0.5;
        double offsetY = (availableSize.Height - contentH) * 0.5;

        bool applyInset = count > 1 && tileInset > 0;
        var result = new Rect[count];
        for (int i = 0; i < count; i++) {
            var r = normalized[i];
            double x = offsetX + (r.X - minX) * scale;
            double y = offsetY + (r.Y - minY) * scale;
            double w = r.Width * scale;
            double h = r.Height * scale;

            if (applyInset) {
                double inset = Math.Min(tileInset, Math.Min(w, h) * 0.08);
                x += inset;
                y += inset;
                w = Math.Max(1.0, w - inset * 2.0);
                h = Math.Max(1.0, h - inset * 2.0);
            } else {
                w = Math.Max(1.0, w);
                h = Math.Max(1.0, h);
            }

            result[i] = new Rect(x, y, w, h);
        }

        return result;
    }
}
