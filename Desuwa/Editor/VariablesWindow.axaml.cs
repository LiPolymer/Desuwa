using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desuwa.Framework.Driving;
using Desuwa.Framework.Editing;
using Desuwa.Framework.Elements;
using Desuwa.Framework.Runtime;
using Desuwa.Framework.Scene;
using FluentIcons.Avalonia.Fluent;
using FluentGlyph = FluentIcons.Common.Icon;
using IContainer = Desuwa.Framework.Elements.IContainer;

namespace Desuwa.Editor;

public partial class VariablesWindow : Window {
    SceneDocument? _document;
    SceneSurface? _surface;
    IDisposable? _watch;
    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly List<VariableRow> _rows = [];

    public VariablesWindow() => InitializeComponent();

    internal void ShowFor(SceneSurface surface, Window owner) {
        _surface = surface;
        _document = surface.Document;
        Dismiss.Click += (_, _) => Close();
        KeyDown += (_, e) => {
            if (!e.Handled && e.Key == Key.Escape) {
                e.Handled = true;
                Close();
            }
        };

        _document.Variables.CollectionChanged += OnCollectionChanged;
        _poll.Tick += OnPollTick;
        Closed += OnClosed;

        Rebuild();
        _poll.Start();
        this.ShowBeside(owner);
    }

    void OnClosed(object? sender, EventArgs e) {
        _poll.Stop();
        _poll.Tick -= OnPollTick;
        _watch?.Dispose();
        _watch = null;
        if (_document != null)
            _document.Variables.CollectionChanged -= OnCollectionChanged;
        ClearRows();
    }

    void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => Rebuild();

    void OnPollTick(object? sender, EventArgs e) {
        if (_surface == null)
            return;
        foreach (var row in _rows)
            row.UpdateLiveValue(_surface);
    }

    void ClearRows() {
        foreach (var row in _rows)
            row.Dispose();
        _rows.Clear();
        VariableList.Children.Clear();
    }

    void Rebuild() {
        if (_document == null || _surface == null)
            return;
        _watch?.Dispose();
        ClearRows();
        var vars = _document.Variables;
        EmptyHint.IsVisible = vars.Count == 0;
        if (vars.Count > 0)
            _watch = _surface.WatchVariables(vars.Select(static v => v.Id));

        var refCounts = _document.Variables.CountReferences();
        foreach (var v in vars) {
            var row = new VariableRow(v, _document, _surface, refCounts.GetValueOrDefault(v.Id));
            _rows.Add(row);
            VariableList.Children.Add(row.Root);
        }
    }

    void AddVariable(DriverValueKind kind) {
        if (_document == null)
            return;
        var name = kind switch {
            DriverValueKind.Bool => $"开关 {_document.Variables.Count + 1}",
            DriverValueKind.Color => $"颜色 {_document.Variables.Count + 1}",
            DriverValueKind.String => $"文本 {_document.Variables.Count + 1}",
            _ => $"变量 {_document.Variables.Count + 1}"
        };
        var variable = new SceneVariable {
            Name = name,
            Kind = kind,
            Value = DriverValue.DefaultFor(kind),
            Drivers = kind == DriverValueKind.Number
                ? [new ValueDriver(SceneVariable.ValueTarget, DriverSources.Wave, DriverCombine.Add, Amount: 1, PeriodSeconds: 4)]
                : []
        };
        _document.Variables.Add(variable);
    }

    void OnAddNumber(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Number);
    void OnAddBool(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Bool);
    void OnAddColor(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.Color);
    void OnAddString(object? sender, RoutedEventArgs e) => AddVariable(DriverValueKind.String);

    void OnDrag(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    void OnResize(object? sender, PointerPressedEventArgs e) {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginResizeDrag(WindowEdge.SouthEast, e);
    }

    sealed class VariableRow : IDisposable {
        readonly SceneVariable _variable;
        readonly DriverSlotButton _driverButton;
        readonly TextBox _nameBox;
        readonly TextBlock _liveValue;
        readonly NumericUpDown? _numBox;
        readonly ToggleSwitch? _boolBox;
        readonly TextBox? _colorBox;
        readonly Border? _colorSwatch;
        readonly TextBox? _textBox;
        bool _updating;

        internal Border Root { get; }

        internal VariableRow(SceneVariable variable, SceneDocument document, SceneSurface surface, int refCount) {
            _variable = variable;

            _nameBox = new TextBox {
                Text = variable.Name,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontWeight = FontWeight.SemiBold,
                Padding = new Thickness(4, 2),
                VerticalAlignment = VerticalAlignment.Center
            };
            _nameBox.TextChanging += (_, _) => {
                if (!_updating && _nameBox.Text != null)
                    _variable.Name = _nameBox.Text;
            };

            var kindChip = new Border {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(5, 1),
                Background = new SolidColorBrush(Color.FromArgb(30, 128, 128, 128)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = DriverMath.KindLabel(variable.Kind), FontSize = 11, Opacity = 0.8 }
            };

            var refText = new TextBlock {
                Text = refCount > 0 ? $"{refCount} 处引用" : "未引用",
                FontSize = 11, Opacity = refCount > 0 ? 0.78 : 0.48,
                VerticalAlignment = VerticalAlignment.Center
            };

            var slot = new DriverSlot(SceneVariable.ValueTarget, variable.Name, variable.Kind,
                Unit: variable.Unit, Min: double.NegativeInfinity, Max: double.PositiveInfinity,
                Clamp: false, DefaultAmount: 1);
            _driverButton = new DriverSlotButton(variable, [slot], surface,
                allowHostSources: false, showBadgeCount: true, isInline: false);

            var delete = new Button {
                Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                Content = new FluentIcon { Icon = FluentGlyph.Dismiss, FontSize = 13 }
            };
            ToolTip.SetTip(delete, "删除变量");
            delete.Click += (_, _) => document.Variables.Remove(_variable);

            var top = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto,Auto"), ColumnSpacing = 6 };
            Grid.SetColumn(kindChip, 1);
            Grid.SetColumn(refText, 2);
            Grid.SetColumn(_driverButton, 3);
            Grid.SetColumn(delete, 4);
            top.Children.Add(_nameBox);
            top.Children.Add(kindChip);
            top.Children.Add(refText);
            top.Children.Add(_driverButton);
            top.Children.Add(delete);

            Control valueEditor;
            switch (variable.Kind) {
                case DriverValueKind.Bool:
                    _boolBox = new ToggleSwitch { IsChecked = variable.Value.AsBool(), OnContent = "开", OffContent = "关" };
                    _boolBox.IsCheckedChanged += (_, _) => {
                        if (!_updating)
                            _variable.Value = DriverValue.FromBool(_boolBox.IsChecked == true);
                    };
                    valueEditor = _boolBox;
                    break;
                case DriverValueKind.Color:
                    _colorSwatch = new Border {
                        Width = 24, Height = 24, CornerRadius = new CornerRadius(4),
                        Background = new SolidColorBrush(variable.Value.AsColor()),
                        BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(64, 128, 128, 128))
                    };
                    _colorBox = new TextBox { Text = DriverValue.FormatColor(variable.Value.AsColor()), HorizontalAlignment = HorizontalAlignment.Stretch };
                    _colorBox.LostFocus += (_, _) => CommitColor();
                    _colorBox.KeyDown += (_, e) => {
                        if (e.Key == Key.Enter)
                            CommitColor();
                    };
                    var colorGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
                    Grid.SetColumn(_colorBox, 1);
                    colorGrid.Children.Add(_colorSwatch);
                    colorGrid.Children.Add(_colorBox);
                    valueEditor = colorGrid;
                    break;
                case DriverValueKind.String:
                    _textBox = new TextBox { Text = variable.Value.AsString(), PlaceholderText = "文本值" };
                    _textBox.TextChanging += (_, _) => {
                        if (!_updating)
                            _variable.Value = DriverValue.FromString(_textBox.Text);
                    };
                    valueEditor = _textBox;
                    break;
                default:
                    _numBox = new NumericUpDown {
                        Value = (decimal)variable.Value.AsNumber(),
                        Increment = 0.5m,
                        FormatString = "0.##",
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    _numBox.ValueChanged += (_, e) => {
                        if (!_updating && e.NewValue is { } v)
                            _variable.Value = DriverValue.FromNumber((double)v);
                    };
                    valueEditor = _numBox;
                    break;
            }

            _liveValue = new TextBlock {
                FontSize = 12,
                Opacity = 0.72,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            UpdateLiveValue(surface);

            var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            Grid.SetColumn(_liveValue, 1);
            bottom.Children.Add(valueEditor);
            bottom.Children.Add(_liveValue);

            Root = new Border {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8),
                BorderThickness = new Thickness(1),
                BorderBrush = new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)),
                Child = new StackPanel { Spacing = 6, Children = { top, bottom } }
            };
            variable.PropertyChanged += OnPropertyChanged;
        }

        void CommitColor() {
            if (_colorBox == null)
                return;
            if (Color.TryParse(_colorBox.Text, out var color)) {
                _variable.Value = DriverValue.FromColor(color);
                if (_colorSwatch != null)
                    _colorSwatch.Background = new SolidColorBrush(color);
            }
        }

        void OnPropertyChanged(object? sender, PropertyChangedEventArgs e) {
            _updating = true;
            try {
                if (e.PropertyName == nameof(SceneVariable.Name) && _nameBox.Text != _variable.Name)
                    _nameBox.Text = _variable.Name;
                if (e.PropertyName == nameof(SceneVariable.Value)) {
                    if (_numBox != null)
                        _numBox.Value = (decimal)_variable.Value.AsNumber();
                    if (_boolBox != null)
                        _boolBox.IsChecked = _variable.Value.AsBool();
                    if (_colorBox != null) {
                        var c = _variable.Value.AsColor();
                        _colorBox.Text = DriverValue.FormatColor(c);
                        if (_colorSwatch != null)
                            _colorSwatch.Background = new SolidColorBrush(c);
                    }
                    if (_textBox != null)
                        _textBox.Text = _variable.Value.AsString();
                }
            } finally {
                _updating = false;
            }
        }

        internal void UpdateLiveValue(SceneSurface surface) {
            if (surface.TryGetVariableValue(_variable.Id, out var val))
                _liveValue.Text = $"实时 {val.AsString()}";
            else
                _liveValue.Text = $"= {_variable.Value.AsString()}";
        }

        public void Dispose() {
            _variable.PropertyChanged -= OnPropertyChanged;
            _driverButton.Dispose();
        }
    }
}
