using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using Avalonia;
using Avalonia.Media;
using Desuwa.CorePlugin.Arrangements.Free;
using Desuwa.CorePlugin.Elements.Clock;
using Desuwa.CorePlugin.Elements.Container;
using Desuwa.CorePlugin.Elements.Note;
using Desuwa.CorePlugin.Elements.SystemStats;
using Desuwa.CorePlugin.Modifiers.Appearance;
using Desuwa.CorePlugin.Modifiers.Motion;
using Desuwa.CorePlugin.Modifiers.Typography;
using Desuwa.CorePlugin.Paint;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Services;

public enum SceneTemplate { GradientClock, FluidDashboard, Blank }

public sealed record ScenePresetInfo(string Id, string Name, DateTimeOffset UpdatedAt);

public sealed class SceneLibrary {
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    readonly string _baseDir;
    readonly string _scenesDir;
    readonly string _indexPath;
    readonly PluginRegistry _registry;
    readonly SceneSerializer _serializer;
    readonly List<ScenePresetInfo> _presets = [];

    public IReadOnlyList<ScenePresetInfo> Presets => _presets;
    public string ActiveSceneId { get; private set; }

    public SceneLibrary(string baseDirectory, PluginRegistry registry, string? preferredActiveId = null) {
        _baseDir = Path.GetFullPath(baseDirectory);
        _scenesDir = Path.Combine(_baseDir, "scenes");
        _indexPath = Path.Combine(_scenesDir, "library.json");
        _registry = registry;
        _serializer = new SceneSerializer(registry);

        Directory.CreateDirectory(_scenesDir);
        LoadIndex();

        if (_presets.Count == 0) {
            var legacy = Path.Combine(_baseDir, "scene.json");
            if (File.Exists(legacy))
                ImportLegacy(legacy);
            else
                CreateFromTemplate(SceneTemplate.GradientClock, "流光时钟");
        }

        ActiveSceneId = !string.IsNullOrWhiteSpace(preferredActiveId) && _presets.Any(p => p.Id == preferredActiveId)
            ? preferredActiveId
            : _presets[0].Id;
    }

    public string GetScenePath(string id) => Path.Combine(_scenesDir, $"{id}.json");

    public ScenePresetInfo CreateFromTemplate(SceneTemplate template, string? name = null) {
        var displayName = string.IsNullOrWhiteSpace(name)
            ? NextName(DefaultTemplateName(template))
            : name.Trim();
        var doc = CreateTemplateDocument(template);
        var id = Guid.NewGuid().ToString("N")[..12];
        WriteDocument(GetScenePath(id), doc);
        var preset = new ScenePresetInfo(id, displayName, DateTimeOffset.Now);
        _presets.Insert(0, preset);
        SaveIndex();
        return preset;
    }

    public ScenePresetInfo Duplicate(string sourceId) {
        var source = _presets.FirstOrDefault(p => p.Id == sourceId)
            ?? throw new KeyNotFoundException($"Unknown preset '{sourceId}'.");
        var name = NextName($"{source.Name} 副本");
        var id = Guid.NewGuid().ToString("N")[..12];
        var sourcePath = GetScenePath(sourceId);
        var destPath = GetScenePath(id);
        if (File.Exists(sourcePath))
            File.Copy(sourcePath, destPath, overwrite: true);
        else
            WriteDocument(destPath, CreateTemplateDocument(SceneTemplate.Blank));

        var preset = new ScenePresetInfo(id, name, DateTimeOffset.Now);
        var index = _presets.FindIndex(p => p.Id == sourceId);
        _presets.Insert(index >= 0 ? index + 1 : _presets.Count, preset);
        SaveIndex();
        return preset;
    }

    public void Rename(string id, string newName) {
        var trimmed = newName?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            throw new ArgumentException("壁纸名称不能为空。", nameof(newName));
        var index = _presets.FindIndex(p => p.Id == id);
        if (index < 0)
            throw new KeyNotFoundException($"Unknown preset '{id}'.");
        _presets[index] = _presets[index] with { Name = trimmed, UpdatedAt = DateTimeOffset.Now };
        SaveIndex();
    }

    public bool Delete(string id) {
        if (_presets.Count <= 1)
            return false;
        var index = _presets.FindIndex(p => p.Id == id);
        if (index < 0)
            return false;
        _presets.RemoveAt(index);
        if (ActiveSceneId == id)
            ActiveSceneId = _presets[0].Id;
        SaveIndex();
        TryDeleteFile(GetScenePath(id));
        TryDeleteFile(GetScenePath(id) + ".bak");
        return true;
    }

    public void SetActive(string id) {
        if (_presets.All(p => p.Id != id))
            throw new KeyNotFoundException($"Unknown preset '{id}'.");
        ActiveSceneId = id;
    }

    public void Touch(string id) {
        var index = _presets.FindIndex(p => p.Id == id);
        if (index < 0)
            return;
        _presets[index] = _presets[index] with { UpdatedAt = DateTimeOffset.Now };
        SaveIndex();
    }

    public void Export(string id, string destinationPath) {
        var source = GetScenePath(id);
        if (!File.Exists(source))
            throw new FileNotFoundException("找不到壁纸场景文件。", source);
        File.Copy(source, destinationPath, overwrite: true);
    }

    public ScenePresetInfo Import(string sourcePath, string? name = null) {
        var bytes = File.ReadAllBytes(sourcePath);
        var doc = _serializer.Deserialize(bytes);
        var baseName = string.IsNullOrWhiteSpace(name)
            ? Path.GetFileNameWithoutExtension(sourcePath)
            : name.Trim();
        var finalName = NextName(string.IsNullOrWhiteSpace(baseName) ? "导入的壁纸" : baseName);
        var id = Guid.NewGuid().ToString("N")[..12];
        WriteDocument(GetScenePath(id), doc);
        var preset = new ScenePresetInfo(id, finalName, DateTimeOffset.Now);
        _presets.Insert(0, preset);
        SaveIndex();
        return preset;
    }

    public SceneDocument CreateTemplateDocument(SceneTemplate template) => template switch {
        SceneTemplate.GradientClock => BuildGradientClock(),
        SceneTemplate.FluidDashboard => BuildFluidDashboard(),
        SceneTemplate.Blank => new SceneDocument(new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip }),
        _ => new SceneDocument(new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip })
    };

    static string DefaultTemplateName(SceneTemplate template) => template switch {
        SceneTemplate.GradientClock => "流光时钟",
        SceneTemplate.FluidDashboard => "极简信息桌面",
        SceneTemplate.Blank => "空白画布",
        _ => "新建壁纸"
    };

    static SceneDocument BuildGradientClock() {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        var layout = (FreeArrangement)root.Arrangement;

        var backdrop = new ContainerElement {
            Name = "流光渐变背景",
            Overflow = ContainerOverflow.Clip,
            IsLocked = true
        };
        backdrop.Modifiers.Add(new BackgroundModifier {
            Brush = new LinearSpec(
                ImmutableArray.Create(
                    new ColorStop(0.0, Color.FromArgb(255, 13, 21, 56)),
                    new ColorStop(0.45, Color.FromArgb(255, 36, 48, 128)),
                    new ColorStop(0.8, Color.FromArgb(255, 92, 42, 146)),
                    new ColorStop(1.0, Color.FromArgb(255, 16, 118, 136))),
                new Point(0, 0),
                new Point(1, 1)),
            CornerRadius = 0
        });
        backdrop.Modifiers.Add(new CursorSpotlightModifier {
            Color = Color.FromArgb(72, 110, 224, 255),
            Radius = 360,
            CornerRadius = 0,
            Opacity = 0.75
        });
        root.Children.Add(backdrop);
        layout.GetPlacement(backdrop).SetFill();

        var clock = new ClockElement { Name = "主时钟", Format = "HH:mm" };
        clock.Modifiers.Add(new TypographyModifier {
            FontSize = 96,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidSpec(Color.FromArgb(245, 255, 255, 255))
        });
        clock.Modifiers.Add(new ShadowModifier {
            Color = Color.FromArgb(140, 0, 12, 36),
            BlurRadius = 28,
            OffsetY = 8
        });
        clock.Modifiers.Add(new ParallaxModifier {
            StrengthX = 22,
            StrengthY = 16,
            Smoothness = 0.14
        });
        root.Children.Add(clock);
        var clockPlacement = layout.GetPlacement(clock);
        clockPlacement.HorizontalPin = HorizontalPin.Center;
        clockPlacement.VerticalPin = VerticalPin.Center;
        clockPlacement.OffsetX = 0;
        clockPlacement.OffsetY = -20;

        return new SceneDocument(root);
    }

    static SceneDocument BuildFluidDashboard() {
        var root = new ContainerElement { Name = "Desktop", Overflow = ContainerOverflow.Clip };
        var layout = (FreeArrangement)root.Arrangement;

        var backdrop = new ContainerElement {
            Name = "渐变背景",
            Overflow = ContainerOverflow.Clip,
            IsLocked = true
        };
        backdrop.Modifiers.Add(new BackgroundModifier {
            Brush = new LinearSpec(
                ImmutableArray.Create(
                    new ColorStop(0.0, Color.FromArgb(255, 28, 42, 112)),
                    new ColorStop(0.55, Color.FromArgb(255, 112, 46, 152)),
                    new ColorStop(1.0, Color.FromArgb(255, 214, 96, 86))),
                new Point(0, 0.2),
                new Point(1, 0.85)),
            CornerRadius = 0
        });
        backdrop.Modifiers.Add(new CursorSpotlightModifier {
            Color = Color.FromArgb(64, 255, 210, 180),
            Radius = 320,
            CornerRadius = 0,
            Opacity = 0.7
        });
        root.Children.Add(backdrop);
        layout.GetPlacement(backdrop).SetFill();

        var clock = new ClockElement { Name = "时间", Format = "HH:mm:ss" };
        clock.Modifiers.Add(new BackgroundModifier {
            Brush = new AcrylicSpec(Color.FromArgb(255, 20, 24, 38), 0.55, 0.45, Color.FromArgb(170, 20, 24, 38)),
            CornerRadius = 16
        });
        clock.Modifiers.Add(new PaddingModifier { Left = 28, Top = 14, Right = 28, Bottom = 14 });
        clock.Modifiers.Add(new CursorSpotlightModifier { Color = Color.FromArgb(90, 255, 255, 255), Radius = 200, CornerRadius = 16 });
        clock.Modifiers.Add(new TypographyModifier {
            FontSize = 54,
            FontWeight = FontWeight.Medium,
            Foreground = new SolidSpec(Colors.White)
        });
        clock.Modifiers.Add(new ParallaxModifier { StrengthX = 16, StrengthY = 12 });
        root.Children.Add(clock);
        var clockPos = layout.GetPlacement(clock);
        clockPos.Left = 96;
        clockPos.Top = 88;

        var stats = new SystemStatsElement { Name = "系统状态" };
        stats.Modifiers.Add(new BackgroundModifier {
            Brush = new AcrylicSpec(Color.FromArgb(255, 20, 24, 38), 0.55, 0.45, Color.FromArgb(170, 20, 24, 38)),
            CornerRadius = 16
        });
        stats.Modifiers.Add(new PaddingModifier { Left = 20, Top = 16, Right = 20, Bottom = 16 });
        stats.Modifiers.Add(new CursorSpotlightModifier { Color = Color.FromArgb(80, 120, 220, 255), Radius = 180, CornerRadius = 16 });
        stats.Modifiers.Add(new TypographyModifier { Foreground = new SolidSpec(Colors.White) });
        stats.Modifiers.Add(new ParallaxModifier { StrengthX = 16, StrengthY = 12 });
        root.Children.Add(stats);
        var statsPos = layout.GetPlacement(stats);
        statsPos.Left = 96;
        statsPos.Top = 228;
        statsPos.Width = 272;

        var note = new NoteElement {
            Name = "桌面便签",
            Title = "今日备忘",
            Text = "在主页点击「编辑桌面」即可自由调整布局、颜色、动效，或更换视频、GIF 与幻灯片壁纸。"
        };
        note.Modifiers.Add(new BackgroundModifier {
            Brush = new AcrylicSpec(Color.FromArgb(255, 24, 24, 36), 0.55, 0.45, Color.FromArgb(170, 24, 24, 36)),
            CornerRadius = 16
        });
        note.Modifiers.Add(new PaddingModifier { Left = 20, Top = 16, Right = 20, Bottom = 16 });
        note.Modifiers.Add(new FloatModifier { AmplitudeY = 6, PeriodSeconds = 5 });
        note.Modifiers.Add(new TypographyModifier { Foreground = new SolidSpec(Colors.White) });
        root.Children.Add(note);
        var notePos = layout.GetPlacement(note);
        notePos.Left = 96;
        notePos.Top = 432;
        notePos.Width = 272;

        return new SceneDocument(root);
    }

    void ImportLegacy(string legacyPath) {
        var id = Guid.NewGuid().ToString("N")[..12];
        var dest = GetScenePath(id);
        File.Copy(legacyPath, dest, overwrite: true);
        _presets.Add(new ScenePresetInfo(id, "默认壁纸", File.GetLastWriteTime(legacyPath)));
        SaveIndex();
    }

    void LoadIndex() {
        _presets.Clear();
        if (!File.Exists(_indexPath))
            return;
        try {
            var items = JsonSerializer.Deserialize<List<ScenePresetInfo>>(File.ReadAllBytes(_indexPath), JsonOptions);
            if (items != null)
                _presets.AddRange(items.Where(p => !string.IsNullOrWhiteSpace(p.Id) && !string.IsNullOrWhiteSpace(p.Name)));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            _presets.Clear();
        }
    }

    void SaveIndex() {
        Directory.CreateDirectory(_scenesDir);
        var temp = $"{_indexPath}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_presets, JsonOptions));
        File.Move(temp, _indexPath, overwrite: true);
    }

    void WriteDocument(string path, SceneDocument doc) {
        var bytes = _serializer.Serialize(doc);
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    string NextName(string baseName) {
        var existing = _presets.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(baseName))
            return baseName;
        for (int i = 2; ; i++) {
            var candidate = $"{baseName} {i}";
            if (!existing.Contains(candidate))
                return candidate;
        }
    }

    static void TryDeleteFile(string path) {
        try {
            if (File.Exists(path))
                File.Delete(path);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Best-effort cleanup.
        }
    }
}
