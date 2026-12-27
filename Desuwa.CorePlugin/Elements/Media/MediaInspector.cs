using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Runtime;
using Desuwa.CorePlugin.Elements.Video;

namespace Desuwa.CorePlugin.Elements.Media;

internal static class MediaInspector {
    internal static Control BuildStatus(MediaElement target, CancellationToken lifetime) {
        var info = new TextBlock { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap };
        var notice = new TextBlock {
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        notice.Bind(TextBlock.ForegroundProperty, notice.GetResourceObservable("SystemFillColorCriticalBrush"));
        var panel = new StackPanel { Spacing = 4, Children = { info, notice } };

        void Sync() {
            if (target.FrameCount > 1) {
                info.Text = $"动图 · {target.FrameCount} 帧";
                info.IsVisible = true;
                notice.IsVisible = false;
            } else if (!string.IsNullOrWhiteSpace(target.StatusError)) {
                info.IsVisible = false;
                notice.Text = target.StatusError;
                notice.IsVisible = true;
            } else {
                notice.IsVisible = false;
                info.IsVisible = target.VideoWidth > 0 && target.VideoHeight > 0;
                if (info.IsVisible) {
                    var duration = TimeSpan.FromSeconds(target.DurationSeconds);
                    var durationText = duration.TotalHours >= 1
                        ? duration.ToString(@"hh\:mm\:ss")
                        : duration.ToString(@"mm\:ss");
                    info.Text = $"{target.VideoWidth} × {target.VideoHeight} · {durationText} · {(target.HasAudio == true ? "有音轨" : "无音轨")}";
                }
            }
            panel.IsVisible = info.IsVisible || notice.IsVisible;
        }

        target.MetadataChanged += Sync;
        lifetime.Register(() => target.MetadataChanged -= Sync);
        Sync();
        return panel;
    }

    internal static Control BuildAdvanced(MediaElement target, InspectorContext context) {
        var advanced = new Expander {
            Header = "视频高级设置", HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = new StackPanel { Spacing = 8, Children = {
                context.EditFields(target, MediaElement.DisableAlphaField), BuildSyncGroupEditor(target, context)
            } }, IsVisible = target.CanVideo
        };
        void Refresh(object? sender, PropertyChangedEventArgs e) => advanced.IsVisible = target.CanVideo;
        target.PropertyChanged += Refresh;
        context.Lifetime.Register(() => target.PropertyChanged -= Refresh);
        return advanced;
    }

    static Control BuildSyncGroupEditor(MediaElement target, InspectorContext context) {
        var groups = context.Services.Get<VideoSyncGroups>();
        var box = new SyncGroupBox {
            MinimumPrefixLength = 1,
            IsTextCompletionEnabled = false,
            FilterMode = AutoCompleteFilterMode.StartsWith,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            MaxDropDownHeight = 160,
            PlaceholderText = "留空独立播放",
            Text = target.SyncGroup
        };
        AutomationProperties.SetName(box, "同步组");

        void RefreshChoices() {
            var names = groups?.Names ?? Array.Empty<string>();
            if (box.ItemsSource is not string[] current || !current.SequenceEqual(names, StringComparer.Ordinal))
                box.ItemsSource = names.ToArray();
        }

        box.Populating += (_, _) => RefreshChoices();
        box.Accepted += name => {
            target.SyncGroup = name.Trim();
            box.Text = target.SyncGroup;
        };
        box.Canceled += () => box.Text = target.SyncGroup;

        void OnChanged(object? sender, PropertyChangedEventArgs e) {
            if (e.PropertyName == nameof(MediaElement.SyncGroup) &&
                !box.IsKeyboardFocusWithin && !box.IsDropDownOpen && box.Text != target.SyncGroup)
                box.Text = target.SyncGroup;
        }
        target.PropertyChanged += OnChanged;
        context.Lifetime.Register(() => {
            target.PropertyChanged -= OnChanged;
            box.IsDropDownOpen = false;
        });
        RefreshChoices();

        var root = new StackPanel {
            Spacing = 4,
            Children = {
                new TextBlock { Text = "同步组", FontSize = 12 },
                box
            }
        };
        FieldHost.Identify(root, target, MediaElement.SyncGroupField.Id);
        return root;
    }

    sealed class SyncGroupBox : AutoCompleteBox {
        protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

        Popup? _popup;
        TextBox? _input;

        internal event Action<string>? Accepted;
        internal event Action? Canceled;

        internal SyncGroupBox() => AddHandler(KeyDownEvent, OnDraftKey, RoutingStrategies.Tunnel);

        protected override void OnApplyTemplate(TemplateAppliedEventArgs e) {
            if (_popup?.Child is { } previous)
                previous.RemoveHandler(PointerPressedEvent, OnSuggestionClick);
            base.OnApplyTemplate(e);
            _input = e.NameScope.Find<TextBox>("PART_TextBox");
            _popup = e.NameScope.Find<Popup>("PART_Popup");
            if (_popup?.Child is { } suggestions)
                suggestions.AddHandler(PointerPressedEvent, OnSuggestionClick, RoutingStrategies.Tunnel);
        }

        void OnSuggestionClick(object? sender, PointerPressedEventArgs e) {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || e.Source is not Control source)
                return;
            var item = source as ListBoxItem ?? source.FindAncestorOfType<ListBoxItem>();
            if (item?.Content is not string name)
                return;
            Accepted?.Invoke(name);
            IsDropDownOpen = false;
            _input?.Focus();
            e.Handled = true;
        }

        void OnDraftKey(object? sender, KeyEventArgs e) {
            if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Enter or Key.Escape))
                return;
            if (_input?.GetVisualDescendants().OfType<TextPresenter>()
                .Any(p => !string.IsNullOrEmpty(p.PreeditText)) == true)
                return;
            if (e.Key == Key.Enter)
                Accepted?.Invoke(Text ?? "");
            else
                Canceled?.Invoke();
            IsDropDownOpen = false;
            e.Handled = true;
        }

        protected override void OnLostFocus(FocusChangedEventArgs e) {
            base.OnLostFocus(e);
            if (!IsKeyboardFocusWithin && !(e.NewFocusedElement is Avalonia.Visual next &&
                _popup?.Child is { } content && (content == next || content.IsVisualAncestorOf(next))))
                Accepted?.Invoke(Text ?? "");
        }
    }
}
