using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Desuwa.Framework.Assets;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;
using Desuwa.Framework.Scene;

namespace Desuwa.Framework.Editing;

public sealed record EditorBuildContext(
    IServiceProvider? Services = null,
    DriverSlot? Units = null,
    InspectorContext? Inspector = null,
    CancellationToken Lifetime = default);

public delegate Control PropertyEditorFactory<T>(IPropertyBinding<T> binding, EditorBuildContext context);

public delegate Control OwnedEditorFactory(OwnedModel model, ModelNode owner, IServiceProvider? services, InspectorContext? context);

/// <summary>
/// Central Avalonia editor factory registry decoupled from pure-data <see cref="PropertyType"/> and <see cref="ModelRegistration"/>.
/// </summary>
public static class EditorRegistry {
    const string MixedPlaceholder = "— 混合值 —";

    static readonly ConditionalWeakTable<PropertyEditorKey, Func<IPropertyBinding, EditorBuildContext, Control>> KeyedFactories = new();
    static readonly ConditionalWeakTable<OwnedRegistration, OwnedEditorFactory> OwnedFactories = new();

    public static void Register<T>(PropertyEditorKey<T> editorKey, PropertyEditorFactory<T> factory) {
        ArgumentNullException.ThrowIfNull(editorKey);
        ArgumentNullException.ThrowIfNull(factory);
        KeyedFactories.Add(editorKey, (binding, ctx) => factory((IPropertyBinding<T>)binding, ctx));
    }

    public static bool TryCreate(IPropertyBinding binding, EditorBuildContext context, out Control? control) {
        ArgumentNullException.ThrowIfNull(binding);
        var type = binding.PropertyType;
        var hints = type.Hints;

        if (hints.EditorKey is { } key && KeyedFactories.TryGetValue(key, out var keyed)) {
            control = keyed(binding, context);
            return true;
        }

        if (hints.Collection is { } collection) {
            control = CollectionPicker.Create(binding, collection, context);
            return true;
        }

        if (hints.Choice is { Choices.Length: > 0 } choices) {
            control = CreateChoiceEditor(binding, choices);
            return true;
        }

        if (hints.File is { SlotType: var slotType } && binding is IPropertyBinding<FileReference?> or IPropertyBinding<ResourceReference?>) {
            control = CreateFileEditor(binding, slotType, context);
            return true;
        }

        if (hints.IsOptional && hints.InnerType != null) {
            control = CreateOptionalEditor(binding, hints.InnerType, context);
            return true;
        }

        if (binding is IPropertyBinding<double> doubleBinding) {
            control = CreateDoubleEditor(doubleBinding, hints.Number, context.Units);
            return true;
        }
        if (binding is IPropertyBinding<int> intBinding) {
            control = CreateIntEditor(intBinding, hints.Number, context.Units);
            return true;
        }
        if (binding is IPropertyBinding<Vector> vectorBinding) {
            control = CreateVectorEditor(vectorBinding, hints.Number, context.Units);
            return true;
        }
        if (binding is IPropertyBinding<Point> pointBinding) {
            control = CreatePointEditor(pointBinding, hints.Number, context.Units);
            return true;
        }
        if (binding is IPropertyBinding<bool> boolBinding) {
            control = CreateBoolEditor(boolBinding);
            return true;
        }
        if (binding is IPropertyBinding<Color> colorBinding) {
            control = CreateColorEditor(colorBinding);
            return true;
        }
        if (binding is IPropertyBinding<string> stringBinding) {
            control = CreateTextEditor(stringBinding, hints.Text, context);
            return true;
        }

        control = null;
        return false;
    }

    public static Control Create(IPropertyBinding binding, EditorBuildContext context) {
        if (TryCreate(binding, context, out var control) && control != null)
            return control;
        return new TextBlock {
            Text = binding.IsMixed ? MixedPlaceholder : binding.ValueObject?.ToString() ?? string.Empty,
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.75
        };
    }


    internal static void RegisterOwned(OwnedRegistration entry, OwnedEditorFactory factory) {
        if (entry.Published || OwnedFactories.TryGetValue(entry, out _))
            throw new InvalidOperationException($"Cannot redefine owned value editor for '{entry.Id}'.");
        OwnedFactories.Add(entry, factory);
    }

    public static Control? CreateOwnedEditor(OwnedRegistration entry, OwnedModel model, ModelNode owner,
        IServiceProvider? services, InspectorContext? context = null) =>
        OwnedFactories.TryGetValue(entry, out var factory) ? factory(model, owner, services, context) : null;

    static Control CreateChoiceEditor(IPropertyBinding binding, ChoiceHints hints) {
        var ids = hints.Choices.Select(c => c.Id).ToList();
        var combo = new ComboBox {
            ItemsSource = hints.Choices.Select(c => c.Label).ToArray(),
            PlaceholderText = MixedPlaceholder,
            MinWidth = 0,
            IsEnabled = !binding.IsReadOnly
        };
        bool syncing = false;

        int IndexOfCurrent() {
            if (binding.IsMixed) return -1;
            var encoded = binding.PropertyType.EncodeBoxed(binding.ValueObject);
            return encoded is JsonValue jv && jv.TryGetValue<string>(out var id) ? ids.IndexOf(id) : -1;
        }

        void Sync() {
            syncing = true;
            try {
                combo.SelectedIndex = IndexOfCurrent();
            } finally {
                syncing = false;
            }
        }

        combo.SelectionChanged += (_, _) => {
            if (syncing || combo.SelectedIndex < 0) return;
            var decoded = binding.PropertyType.DecodeBoxed(JsonValue.Create(ids[combo.SelectedIndex]));
            binding.SetObject(decoded);
        };
        binding.Changed += Sync;
        Sync();
        return combo;
    }

    static Control CreateFileEditor(IPropertyBinding binding, FileSlotType slotType, EditorBuildContext context) {
        var picker = new FilePicker { IsEnabled = !binding.IsReadOnly };
        if (context.Services != null)
            picker.Bind(context.Services, slotType, context.Lifetime);
        bool syncing = false;

        void Sync() {
            syncing = true;
            try {
                picker.IsMixed = binding.IsMixed;
                if (!binding.IsMixed)
                    picker.Value = binding.ValueObject as ResourceReference;
            } finally {
                syncing = false;
            }
        }

        picker.ValueChanged += next => {
            if (!syncing)
                binding.SetObject(next);
        };
        binding.Changed += Sync;
        Sync();
        return picker;
    }

    static Control CreateOptionalEditor(IPropertyBinding binding, PropertyType innerType, EditorBuildContext context) {
        var toggle = new CheckBox {
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !binding.IsReadOnly
        };
        var innerBinding = innerType.CreateOptionalInnerBinding(
            binding,
            binding.PropertyType.Hints.EnabledDefault ?? binding.DefaultObject);
        var innerControl = Create(innerBinding, context);
        innerControl.HorizontalAlignment = HorizontalAlignment.Stretch;
        var emptyLabel = new TextBlock {
            Text = "自动 / 未设置",
            VerticalAlignment = VerticalAlignment.Center,
            Opacity = 0.55
        };
        var host = new Panel {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Children = { innerControl, emptyLabel }
        };
        var panel = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        Grid.SetColumn(host, 1);
        panel.Children.Add(toggle);
        panel.Children.Add(host);

        object? lastNonNull = binding.IsMixed ? null : binding.ValueObject;
        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                if (binding.IsMixed) {
                    toggle.IsThreeState = true;
                    toggle.IsChecked = null;
                    innerControl.IsVisible = true;
                    innerControl.IsEnabled = !binding.IsReadOnly;
                    emptyLabel.IsVisible = false;
                } else {
                    toggle.IsThreeState = false;
                    var value = binding.ValueObject;
                    bool hasValue = value != null;
                    if (hasValue) lastNonNull = value;
                    toggle.IsChecked = hasValue;
                    innerControl.IsVisible = hasValue;
                    innerControl.IsEnabled = hasValue && !binding.IsReadOnly;
                    emptyLabel.IsVisible = !hasValue;
                }
            } finally {
                syncing = false;
            }
        }

        toggle.IsCheckedChanged += (_, _) => {
            if (syncing) return;
            if (toggle.IsChecked != true) {
                binding.SetObject(null);
            } else {
                var fallback = lastNonNull
                    ?? binding.PropertyType.Hints.EnabledDefault
                    ?? binding.DefaultObject
                    ?? innerType.DefaultInstance();
                binding.SetObject(fallback);
            }
        };
        binding.Changed += Sync;
        Sync();
        return panel;
    }

    static Control CreateDoubleEditor(IPropertyBinding<double> binding, NumberHints? hints, DriverSlot? units) {
        double scale = units?.DisplayScale ?? hints?.DisplayScale ?? 1;
        double min = hints?.Min ?? -DriverMath.MaxAmount;
        double max = hints?.Max ?? DriverMath.MaxAmount;
        bool clamp = hints?.Clamp ?? true;
        double step = units?.SmallChange ?? (hints?.Step ?? 0.1) * scale;
        if (!double.IsFinite(step) || step <= 0) step = 0.1;
        double large = units?.LargeChange ?? (hints?.LargeStep is { } ls ? ls * scale : step * 10);
        double drag = units?.DragStep ?? (hints?.DragStep is { } ds ? ds * scale : step);
        string format = units?.Format ?? hints?.Format ?? "0.###";

        double initVal = binding.IsMixed ? binding.DefaultValue : binding.Value;
        double low = clamp ? Math.Min(initVal, min) * scale : double.NegativeInfinity;
        double high = clamp ? Math.Max(initVal, max) * scale : double.PositiveInfinity;

        var box = new ScrubNumber {
            Minimum = low,
            Maximum = high,
            SmallChange = step,
            LargeChange = large,
            DragStep = drag,
            Format = format,
            ShowFill = double.IsFinite(low) && double.IsFinite(high) && high > low && high - low <= 1000,
            MinWidth = 0,
            IsEnabled = !binding.IsReadOnly
        };

        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                box.IsMixed = binding.IsMixed;
                if (!binding.IsMixed)
                    box.Value = binding.Value * scale;
            } finally {
                syncing = false;
            }
        }

        box.DragStarted += binding.BeginEdit;
        box.DragEnded += binding.EndEdit;
        box.DragCancelled += binding.CancelEdit;
        box.ValueCommitted += v => {
            if (syncing) return;
            double next = v / scale;
            if (!binding.IsMixed && binding.Field.Id == "lineHeight") {
                double current = binding.Value;
                if (current == 0 && next is > 0 and < 8 && binding.Field.Accepts(8))
                    next = 8;
                else if (current >= 8 && next is > 0 and < 8 && binding.Field.Accepts(0))
                    next = 0;
            }
            binding.Set(next);
            if (!binding.IsMixed && Math.Abs(box.Value - binding.Value * scale) > 1e-9) {
                syncing = true;
                try { box.Value = binding.Value * scale; }
                finally { syncing = false; }
            }
        };
        binding.Changed += Sync;
        Sync();
        return box;
    }

    static Control CreateIntEditor(IPropertyBinding<int> binding, NumberHints? hints, DriverSlot? units) {
        double min = hints?.Min ?? -DriverMath.MaxAmount;
        double max = hints?.Max ?? DriverMath.MaxAmount;
        bool clamp = hints?.Clamp ?? true;
        double step = Math.Max(1, Math.Round(units?.SmallChange ?? hints?.Step ?? 1));
        double large = Math.Max(step, Math.Round(units?.LargeChange ?? hints?.LargeStep ?? step * 5));

        double initVal = binding.IsMixed ? binding.DefaultValue : binding.Value;
        double low = clamp ? Math.Min(initVal, min) : double.NegativeInfinity;
        double high = clamp ? Math.Max(initVal, max) : double.PositiveInfinity;

        var box = new ScrubNumber {
            Minimum = low,
            Maximum = high,
            SmallChange = step,
            LargeChange = large,
            DragStep = step,
            InputDigits = 0,
            Format = "0",
            ShowFill = double.IsFinite(low) && double.IsFinite(high) && high > low && high - low <= 1000,
            MinWidth = 0,
            IsEnabled = !binding.IsReadOnly
        };

        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                box.IsMixed = binding.IsMixed;
                if (!binding.IsMixed)
                    box.Value = binding.Value;
            } finally {
                syncing = false;
            }
        }

        box.DragStarted += binding.BeginEdit;
        box.DragEnded += binding.EndEdit;
        box.DragCancelled += binding.CancelEdit;
        box.ValueCommitted += v => {
            if (syncing) return;
            binding.Set((int)Math.Round(v));
            if (!binding.IsMixed && Math.Abs(box.Value - binding.Value) > 1e-9) {
                syncing = true;
                try { box.Value = binding.Value; }
                finally { syncing = false; }
            }
        };
        binding.Changed += Sync;
        Sync();
        return box;
    }

    static Control CreateVectorEditor(IPropertyBinding<Vector> binding, NumberHints? hints, DriverSlot? units) {
        double scale = units?.DisplayScale ?? hints?.DisplayScale ?? 1;
        double min = hints?.Min ?? -DriverMath.MaxAmount;
        double max = hints?.Max ?? DriverMath.MaxAmount;
        double step = units?.SmallChange ?? (hints?.Step ?? 1) * scale;
        if (!double.IsFinite(step) || step <= 0) step = 0.1;
        string format = units?.Format ?? hints?.Format ?? "0.###";
        bool allowRatio = hints?.AllowRatioLock == true && min > 0;

        var pair = new VectorField(min, max, step, scale, allowRatio: allowRatio, format: format) {
            IsEnabled = !binding.IsReadOnly
        };
        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                pair.IsMixed = binding.IsMixed;
                if (!binding.IsMixed)
                    pair.Value = binding.Value;
            } finally {
                syncing = false;
            }
        }

        pair.DragStarted += binding.BeginEdit;
        pair.DragEnded += binding.EndEdit;
        pair.DragCancelled += binding.CancelEdit;
        pair.Edited += v => {
            if (!syncing)
                binding.Set(v);
        };
        binding.Changed += Sync;
        Sync();
        return pair;
    }

    static Control CreatePointEditor(IPropertyBinding<Point> binding, NumberHints? hints, DriverSlot? units) {
        double scale = units?.DisplayScale ?? hints?.DisplayScale ?? 1;
        double min = hints?.Min ?? -DriverMath.MaxAmount;
        double max = hints?.Max ?? DriverMath.MaxAmount;
        double step = units?.SmallChange ?? (hints?.Step ?? 1) * scale;
        if (!double.IsFinite(step) || step <= 0) step = 0.1;
        string format = units?.Format ?? hints?.Format ?? "0.###";

        var pair = new VectorField(min, max, step, scale, format: format) {
            IsEnabled = !binding.IsReadOnly
        };
        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                pair.IsMixed = binding.IsMixed;
                if (!binding.IsMixed)
                    pair.Value = new Vector(binding.Value.X, binding.Value.Y);
            } finally {
                syncing = false;
            }
        }

        pair.DragStarted += binding.BeginEdit;
        pair.DragEnded += binding.EndEdit;
        pair.DragCancelled += binding.CancelEdit;
        pair.Edited += v => {
            if (!syncing)
                binding.Set(new Point(v.X, v.Y));
        };
        binding.Changed += Sync;
        Sync();
        return pair;
    }

    static Control CreateBoolEditor(IPropertyBinding<bool> binding) {
        var toggle = new ToggleSwitch {
            IsEnabled = !binding.IsReadOnly,
            MinWidth = 0,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        toggle.Classes.Add("compact");
        bool syncing = false;
        void Sync() {
            syncing = true;
            try {
                if (binding.IsMixed) {
                    toggle.Classes.Set("mixed", true);
                    toggle.IsThreeState = true;
                    toggle.OffContent = "混合";
                    toggle.OnContent = "混合";
                    toggle.IsChecked = null;
                } else {
                    toggle.Classes.Set("mixed", false);
                    toggle.IsThreeState = false;
                    toggle.OffContent = "";
                    toggle.OnContent = "";
                    toggle.IsChecked = binding.Value;
                }
            } finally {
                syncing = false;
            }
        }

        toggle.IsCheckedChanged += (_, _) => {
            if (!syncing && toggle.IsChecked is { } value)
                binding.Set(value);
        };
        binding.Changed += Sync;
        Sync();
        return toggle;
    }

    static Control CreateColorEditor(IPropertyBinding<Color> binding) {
        var picker = new ColorPicker {
            IsAlphaEnabled = true,
            IsAlphaVisible = true,
            MinWidth = 0,
            IsEnabled = !binding.IsReadOnly
        };
        var hex = new TextBox {
            FontFamily = new FontFamily("Consolas"),
            MinWidth = 0,
            IsEnabled = !binding.IsReadOnly
        };
        string formatted = string.Empty;
        bool syncing = false;

        void Sync() {
            syncing = true;
            try {
                if (binding.IsMixed) {
                    formatted = string.Empty;
                    hex.PlaceholderText = MixedPlaceholder;
                    if (!hex.IsKeyboardFocusWithin) hex.Text = string.Empty;
                } else {
                    var c = binding.Value;
                    formatted = DriverValue.FormatColor(c);
                    hex.PlaceholderText = null;
                    if (picker.Color != c) picker.Color = c;
                    if (!hex.IsKeyboardFocusWithin && hex.Text != formatted) hex.Text = formatted;
                }
            } finally {
                syncing = false;
            }
        }

        picker.ColorChanged += (_, e) => {
            if (syncing) return;
            formatted = DriverValue.FormatColor(e.NewColor);
            hex.PlaceholderText = null;
            hex.Text = formatted;
            binding.Set(e.NewColor);
        };

        void CommitHex() {
            if (Color.TryParse(hex.Text, out var color)) {
                picker.Color = color;
                binding.Set(color);
            } else if (!binding.IsMixed) {
                hex.Text = formatted;
            }
        }

        hex.LostFocus += (_, _) => CommitHex();
        hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) CommitHex(); };
        Grid.SetColumn(hex, 1);
        binding.Changed += Sync;
        Sync();
        return new Grid {
            ColumnDefinitions = new ColumnDefinitions("56,*"),
            ColumnSpacing = 6,
            Children = { picker, hex }
        };
    }

    static Control CreateTextEditor(IPropertyBinding<string> binding, TextHints? hints, EditorBuildContext context) {
        TextBox text;
        if (hints is { IsTemplate: true }) {
            text = new TemplateTextBox {
                Variables = context.Inspector?.Variables ?? [],
                Suggestions = hints.Suggestions.IsDefault ? [] : hints.Suggestions,
                Dialects = hints.Dialects.IsDefault ? [] : hints.Dialects,
                MaxHeight = 240
            };
            ToolTip.SetTip(text, "输入 { 或点击右上角 {+} 插入变量与动态内容 · 双击胶囊可编辑格式或替换");
        } else text = new TextBox();
        text.MinWidth = 0;
        text.AcceptsReturn = hints?.Multiline == true;
        text.TextWrapping = text.AcceptsReturn ? TextWrapping.Wrap : TextWrapping.NoWrap;
        text.MinHeight = text.AcceptsReturn ? 72 : 0;
        text.IsEnabled = !binding.IsReadOnly;
        if (hints?.Monospace == true)
            text.FontFamily = new FontFamily("Consolas");

        bool syncing = false;
        void RevertToValid() {
            syncing = true;
            try {
                DataValidationErrors.ClearErrors(text);
                text.Text = binding.IsMixed ? string.Empty : binding.Value;
            } finally {
                syncing = false;
            }
        }

        void Sync() {
            syncing = true;
            try {
                if (binding.IsMixed) {
                    text.PlaceholderText = MixedPlaceholder;
                    if (!text.IsKeyboardFocusWithin) {
                        DataValidationErrors.ClearErrors(text);
                        text.Text = string.Empty;
                    }
                } else {
                    text.PlaceholderText = hints?.Placeholder;
                    if (!DataValidationErrors.GetHasErrors(text) && text.Text != binding.Value) {
                        text.Text = binding.Value;
                    } else if (!text.IsKeyboardFocusWithin && text.Text != binding.Value) {
                        DataValidationErrors.ClearErrors(text);
                        text.Text = binding.Value;
                    }
                }
            } finally {
                syncing = false;
            }
        }

        text.TextChanging += (_, _) => {
            if (syncing) return;
            var draft = text.Text ?? string.Empty;
            if (binding.IsMixed && draft.Length == 0 && !text.IsKeyboardFocusWithin)
                return;
            if (binding.Field.AcceptsObject(draft)) {
                DataValidationErrors.ClearErrors(text);
                binding.Set(draft);
            } else {
                DataValidationErrors.SetError(text, new FormatException("格式无效，未提交。失焦或按 Esc 恢复。"));
            }
        };
        text.LostFocus += (_, _) => {
            if (DataValidationErrors.GetHasErrors(text))
                RevertToValid();
            else if (binding.IsMixed && string.IsNullOrEmpty(text.Text))
                Sync();
        };
        text.KeyDown += (_, e) => {
            if (e.Key == Key.Escape && DataValidationErrors.GetHasErrors(text)) {
                RevertToValid();
                e.Handled = true;
            }
        };
        binding.Changed += Sync;
        Sync();
        return text;
    }
}

/// <summary>Editing-layer extensions for attaching custom Avalonia editors without coupling content model types to <see cref="Control"/>.</summary>
public static class PropertyEditorExtensions {
    public static PropertyType<T> WithEditor<T>(this PropertyType<T> type, PropertyEditorFactory<T> factory) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(factory);
        var key = new PropertyEditorKey<T>();
        EditorRegistry.Register(key, factory);
        return type.WithEditorKey(key);
    }

    public static PropertyType<T> WithEditor<T>(this PropertyType<T> type,
        Func<T, Action<T>, IServiceProvider?, (Control Editor, Action<T> Sync)> factory) {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(factory);
        return type.WithEditor((binding, ctx) => {
            bool syncing = false;
            var (control, sync) = factory(binding.IsMixed ? binding.DefaultValue : binding.Value, next => {
                if (!syncing) binding.Set(next);
            }, ctx.Services);
            binding.Changed += () => {
                if (binding.IsMixed) return;
                syncing = true;
                try { sync(binding.Value); }
                finally { syncing = false; }
            };
            return control;
        });
    }

    public static ModelField<T> WithEditor<T>(this ModelField<T> field, PropertyEditorFactory<T> factory) {
        ArgumentNullException.ThrowIfNull(field);
        return field.WithType(field.TypedType.WithEditor(factory));
    }

    public static ModelField<T> WithEditor<T>(this ModelField<T> field,
        Func<T, Action<T>, IServiceProvider?, (Control Editor, Action<T> Sync)> factory) {
        ArgumentNullException.ThrowIfNull(field);
        return field.WithType(field.TypedType.WithEditor(factory));
    }
}

public static class OwnedEditorExtensions {
    /// <summary>Registers a composite Avalonia editor for an <see cref="OwnedModel"/> without coupling <see cref="OwnedRegistration"/> to <see cref="Control"/>.</summary>
    public static OwnedBuilder<T> ValueEditor<T>(this OwnedBuilder<T> builder, string label,
        Func<T, ModelNode, IServiceProvider?, InspectorContext?, Control> create) where T : OwnedModel {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(create);
        var entry = builder.Registration;
        if (entry.Published)
            throw new InvalidOperationException($"Cannot redefine owned editor on published registration '{entry.Id}'.");
        EditorRegistry.RegisterOwned(entry, (model, owner, services, context) => create((T)model, owner, services, context));
        entry.Label = label;
        entry.IsEditable = true;
        return builder;
    }
}

public static class ParameterEditorExtensions {
    public static (Control Editor, Action<ParameterValue> Sync) CreateEditor(
        this ExposedParameter parameter,
        ParameterValue initial,
        Action<ParameterValue> commit,
        IServiceProvider? services,
        InspectorContext? context = null) {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(commit);

        var current = initial;
        bool syncing = false;

        void Changed(ParameterValue next) {
            if (syncing || next == current || !parameter.Accepts(next)) return;
            current = next;
            commit(next);
        }

        if (parameter.EditorField is { } field) {
            var binding = parameter.CreatePreviewBinding(initial, Changed);
            var buildCtx = new EditorBuildContext(services, field.Slot, context, context?.Lifetime ?? CancellationToken.None);
            var control = EditorRegistry.Create(binding, buildCtx);
            return (new FieldHost(control), value => {
                if (value == current || !parameter.Accepts(value)) return;
                syncing = true;
                try {
                    current = value;
                    binding.SetObject(parameter.DecodeToObject(value));
                } finally {
                    syncing = false;
                }
            });
        } else {
            // Edit a detached copy, including stops and nested drivers. Only a committed change
            // creates an instance override; opening the editor never mutates the template.
            var model = parameter.CloneOwnedFrom(initial);
            var control = EditorRegistry.CreateOwnedEditor(parameter.Source.Owned!, model,
                ((OwnedModel)parameter.Source.Model).Owner!, services, context)
                ?? throw new InvalidOperationException($"No value editor registered for '{parameter.Source.Owned!.Id}'.");
            void Publish() {
                if (!syncing) Changed(parameter.SnapshotOwned(model));
            }
            model.PropertyChanged += (_, _) => Publish();
            model.ChildChanged += Publish;
            model.Drivers.Changed += Publish;
            return (new FieldHost(control), value => {
                if (value == current) return;
                syncing = true;
                try {
                    current = value;
                    parameter.ApplyOwnedFrom(value, model);
                } finally {
                    syncing = false;
                }
            });
        }
    }
}
