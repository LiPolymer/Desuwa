using Avalonia.Controls;
using Avalonia.Media;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Plugins;

namespace Desuwa.Framework.Editing;

/// <summary>A replayable lesson. The factory must return a fresh, detached model for each run.</summary>
public sealed class Ponder<T>(Func<T> create) where T : class, IDrivable {
    sealed record Step(ModelField Field, string Text, Action<T> Prepare, Func<T, bool>? Goal);
    readonly List<Step> _steps = [];

    public Ponder<T> Show<V>(ModelField<V> field, V value, string text) {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (!field.IsWritable || !field.Accepts(value)) throw new ArgumentException(field.Id, nameof(value));
        _steps.Add(new(field, text, model => field.Write(model, value), null));
        return this;
    }

    public Ponder<T> Try<V>(ModelField<V> field, Func<V, bool> goal, string text) {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        ArgumentNullException.ThrowIfNull(goal);
        if (!field.IsWritable) throw new ArgumentException(field.Id, nameof(field));
        _steps.Add(new(field, text, _ => { }, model => goal(field.Read(model))));
        return this;
    }

    public Session Start() {
        if (_steps.Count == 0) throw new InvalidOperationException("Add a Ponder step first.");
        return new(this);
    }

    public sealed class Session : IDisposable {
        readonly Step[] _steps;
        readonly Func<T> _create;
        public T Model { get; private set; }
        public int Index { get; private set; }
        public int Count => _steps.Length;
        public string Text => _steps[Index].Text;
        public bool Interactive => _steps[Index].Goal != null;
        public bool Ready => _steps[Index].Goal?.Invoke(Model) ?? true;
        public IPropertyBinding Binding { get; private set; }

        internal Session(Ponder<T> lesson) {
            _steps = [.. lesson._steps];
            _create = lesson.CreateModel;
            Model = _create();
            Binding = Enter();
        }

        IPropertyBinding Enter() {
            var step = _steps[Index];
            step.Prepare(Model);
            return step.Field.CreateModelBinding(Model);
        }

        public bool Next() {
            if (Index + 1 >= Count || !Ready) return false;
            Binding.Dispose();
            Index++;
            Binding = Enter();
            return true;
        }

        public void Replay() {
            Binding.Dispose();
            Model = _create();
            Index = 0;
            Binding = Enter();
        }

        public void Dispose() => Binding.Dispose();
    }

    T CreateModel() => create();

    /// <summary>Render a single-field exercise with a live preview, outside document history.</summary>
    public Control Build(string title, InspectorContext context, Func<T, Control> preview) {
        var panel = new StackPanel { Spacing = 6 };
        Session? session = null;
        CancellationTokenSource? lifetime = null;

        void ClearStep() {
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            panel.Children.Clear();
        }

        void Close() {
            ClearStep();
            session?.Dispose();
            session = null;
            var start = new Button { Content = title };
            start.Click += (_, _) => Render(session = Start());
            panel.Children.Add(start);
        }

        void Render(Session run) {
            ClearStep();
            lifetime = new();
            var binding = run.Binding;
            var display = preview(run.Model);
            var last = run.Index == run.Count - 1;
            var next = new Button { Content = last ? "完成" : "下一步", IsEnabled = run.Ready };
            var replay = new Button { Content = "重播" };
            var close = new Button { Content = "退出" };
            panel.Children.Add(new TextBlock {
                Text = $"{run.Index + 1}/{run.Count} · {binding.Field.Label}\n{run.Text}",
                TextWrapping = TextWrapping.Wrap
            });
            panel.Children.Add(display);
            if (run.Interactive) {
                var editor = FieldHost.Bind(binding, new(context.Services, binding.Field.Slot, Lifetime: lifetime.Token));
                panel.Children.Add(editor);
                binding.Changed += () => {
                    display.InvalidateVisual();
                    next.IsEnabled = run.Ready;
                };
            }
            next.Click += (_, _) => {
                if (last) Close();
                else if (run.Next()) Render(run);
            };
            replay.Click += (_, _) => { run.Replay(); Render(run); };
            close.Click += (_, _) => Close();
            panel.Children.Add(new WrapPanel { Children = { next, replay, close } });
        }

        Close();
        context.Lifetime.Register(() => {
            lifetime?.Cancel();
            lifetime?.Dispose();
            session?.Dispose();
        });
        return panel;
    }
}
