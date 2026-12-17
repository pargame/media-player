using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace RoboaEditor.App.Photo;

/// <summary>사진 편집 패널이 시키는 일. 탭(ViewerPane.Photo.cs)이 맡는다.</summary>
internal interface IPhotoHost
{
    void Apply(PhotoStep step);
    /// <summary>미리 보던 색 보정과 기울기를 사진에 적용한다.</summary>
    void Settle();
    /// <summary>색 보정과 기울기를 화면에만 미리 보인다. 다른 일을 하거나 저장할 때 사진에 적용된다.</summary>
    /// <summary>keepCorners면 기울인 사진을 자르지 않고 모서리를 투명하게 남긴다.</summary>
    void Preview(Tone tone, double tilt, bool keepCorners);
    void Undo();
    void Redo();
    void Reset();
    /// <summary>누르고 있는 동안 처음 사진을 보인다.</summary>
    void ShowOriginal(bool show);
    void PickPicture();
    void Save(bool asNew);
    void ClosePanel();
}

/// <summary>사진 편집 패널. 위에서부터 도구와 그 도구의 설정, 돌리기, 색 보정, 크기가 있고 아래에 되돌리기와 저장이 있다.</summary>
internal sealed class PhotoPanel : Border
{
    private static readonly Color[] Swatches =
        [Colors.White, Colors.Black, Color.FromRgb(0xE5, 0x39, 0x35), Color.FromRgb(0xFB, 0xC0, 0x2D), Color.FromRgb(0x43, 0xA0, 0x47), Color.FromRgb(0x1E, 0x88, 0xE5), Color.FromRgb(0x8E, 0x24, 0xAA)];

    private static readonly (PhotoTool Tool, string Name, string Hint)[] Tools =
    [
        (PhotoTool.Crop, "자르기", "네모의 모서리를 끌어 남길 곳을 정하고 '이대로 자르기'를 누르세요."),
        (PhotoTool.Mosaic, "모자이크", "가릴 곳을 사진 위에서 끌어 네모로 잡으세요."),
        (PhotoTool.Blur, "흐리게", "흐리게 할 곳을 사진 위에서 끌어 네모로 잡으세요."),
        (PhotoTool.Text, "글씨", "글을 쓰고 사진에서 넣을 자리를 누르세요."),
        (PhotoTool.Pen, "펜", "사진 위에서 끌어 그리세요."),
        (PhotoTool.Rectangle, "네모", "끌어서 그리세요. Shift를 누르면 정사각형이 돼요."),
        (PhotoTool.Ellipse, "원", "끌어서 그리세요. Shift를 누르면 동그란 원이 돼요."),
        (PhotoTool.Arrow, "화살표", "시작할 곳에서 가리킬 곳으로 끄세요."),
        (PhotoTool.Picture, "그림 얹기", "얹은 그림을 끌어서 옮기고 모서리로 크기를 바꾼 뒤 '붙이기'를 누르세요."),
    ];

    private readonly IPhotoHost _host;
    private readonly PhotoOverlay _overlay;
    private readonly Dictionary<PhotoTool, ToggleButton> _toolButtons = [];
    private readonly StackPanel _options = new();
    private readonly List<Slider> _toneSliders = [];
    private readonly Slider _tilt;
    private readonly CheckBox _keepCorners;
    private readonly Button _undo;
    private readonly Button _redo;
    private readonly Button _reset;
    private readonly TextBox _width;
    private readonly TextBox _height;
    private readonly TextBlock _cropSize = new() { FontSize = 12, Margin = new Thickness(0, 8, 0, 0) };
    private bool _updating;
    private double _aspect = 1;

    public PhotoPanel(IPhotoHost host, PhotoOverlay overlay)
    {
        _host = host;
        _overlay = overlay;
        _overlay.BoxChanged += () => _cropSize.Text = $"{_overlay.Box.Width:0} × {_overlay.Box.Height:0}";
        _cropSize.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Width = 300;
        Margin = new Thickness(0, 12, 12, 12);
        CornerRadius = new CornerRadius(18);
        BorderThickness = new Thickness(1);
        SetResourceReference(BackgroundProperty, "BarBrush");
        SetResourceReference(BorderBrushProperty, "DividerBrush");

        _undo = Icon("", "실행 취소 (Ctrl+Z)", host.Undo);
        _redo = Icon("", "다시 실행 (Ctrl+Y)", host.Redo);
        var close = Icon("", "닫기 (Esc)", host.ClosePanel);
        close.FontSize = 12;
        var header = new DockPanel { Margin = new Thickness(18, 14, 12, 4) };
        foreach (var button in new[] { close, _redo, _undo })
        {
            DockPanel.SetDock(button, Dock.Right);
            header.Children.Add(button);
        }
        header.Children.Add(new TextBlock { Text = "사진 고치기", FontSize = 17, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(header, Dock.Top);

        var tools = new WrapPanel();
        foreach (var (tool, name, _) in Tools)
        {
            var chip = Chip(name);
            chip.Click += (_, _) => Choose(chip.IsChecked == true ? tool : PhotoTool.None);
            _toolButtons[tool] = chip;
            tools.Children.Add(chip);
        }

        var turns = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                Icon("", "왼쪽으로 90도", () => host.Apply(PhotoSteps.Rotate(-90)), mirrored: true),
                Icon("", "오른쪽으로 90도", () => host.Apply(PhotoSteps.Rotate(90))),
                Icon("", "좌우 뒤집기", () => host.Apply(PhotoSteps.Flip(true))),
                Icon("", "위아래 뒤집기", () => host.Apply(PhotoSteps.Flip(false))),
            },
        };
        var (tiltRow, tilt) = Level("기울기", -20, 20, 0, _ => Preview());
        _tilt = tilt;
        _keepCorners = new CheckBox
        {
            Style = (Style)FindResource("PanelCheck"), Content = "자르지 않고 통째로 돌리기", Margin = new Thickness(0, 6, 0, 0),
            ToolTip = "끄면 원래 비율대로 빈 모서리 없이 안쪽만 남기고, 켜면 사진 전체가 돌아가고 빈 모서리는 투명해져요",
        };
        _keepCorners.Click += (_, _) => { if (_tilt.Value != 0) Preview(); };

        var tones = new StackPanel();
        foreach (var name in new[] { "밝기", "대비", "채도", "색온도", "어두운 곳", "밝은 곳" })
        {
            var (row, slider) = Level(name, -100, 100, 0, _ => Preview());
            _toneSliders.Add(slider);
            tones.Children.Add(row);
        }
        var effects = new WrapPanel
        {
            Margin = new Thickness(0, 10, 0, 0),
            Children =
            {
                Action("자동 보정", () => host.Apply(PhotoSteps.AutoLevels())),
                Action("선명하게", () => host.Apply(PhotoSteps.Sharpen(40))),
                Action("흑백", () => host.Apply(PhotoSteps.Grayscale())),
                Action("세피아", () => host.Apply(PhotoSteps.Sepia())),
                Action("배경 지우기", () => host.Apply(PhotoSteps.RemoveBackground(0)), "종이나 단색 벽처럼 한 가지 색에 가까운 배경을 투명하게 해요"),
            },
        };

        _width = Digits("너비(픽셀)");
        _height = Digits("높이(픽셀)");
        _width.TextChanged += (_, _) => Follow(_width, _height, w => w / _aspect);
        _height.TextChanged += (_, _) => Follow(_height, _width, h => h * _aspect);
        var apply = Action("바꾸기", ResizePhoto);
        apply.Margin = new Thickness(8, 0, 0, 0);
        var by = new TextBlock { Text = "×", Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var size = new StackPanel { Orientation = Orientation.Horizontal, Children = { _width, by, _height, apply } };

        var body = new StackPanel
        {
            Margin = new Thickness(18, 4, 14, 14),
            Children =
            {
                tools, _options,
                Title("돌리기"), turns, tiltRow, _keepCorners,
                Title("색 보정"), tones, effects,
                Title("크기"), size,
            },
        };

        _reset = Action("처음으로", host.Reset, "고친 것을 모두 되돌려요. 이것도 실행 취소할 수 있어요");
        var compare = Action("원본 보기", () => { }, "누르고 있는 동안 처음 사진을 보여 줘요");
        compare.PreviewMouseLeftButtonDown += (_, _) => host.ShowOriginal(true);
        compare.PreviewMouseLeftButtonUp += (_, _) => host.ShowOriginal(false);
        compare.LostMouseCapture += (_, _) => host.ShowOriginal(false);
        var save = new Button { Style = (Style)FindResource("AccentButton"), Content = "저장", Padding = new Thickness(0, 11, 0, 11), ToolTip = "저장 (Ctrl+S)" };
        save.Click += (_, _) => host.Save(false);
        var saveAs = new Button { Style = (Style)FindResource("SecondaryButton"), Content = "다른 이름으로", Padding = new Thickness(0, 11, 0, 11), Margin = new Thickness(0, 0, 8, 0) };
        saveAs.Click += (_, _) => host.Save(true);
        Grid.SetColumn(save, 1);
        var footer = new StackPanel
        {
            Margin = new Thickness(18, 10, 18, 18),
            Children =
            {
                new WrapPanel { Children = { compare, _reset } },
                new Grid
                {
                    ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition() },
                    Children = { saveAs, save },
                },
            },
        };
        DockPanel.SetDock(footer, Dock.Bottom);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false };
        scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("ThinScrollBar")));
        Child = new DockPanel { Children = { header, footer, scroll } };
        ShowOptions(PhotoTool.None);
    }

    /// <summary>도구를 고른다. None이면 도구를 놓는다.</summary>
    public void Choose(PhotoTool tool)
    {
        if (tool == PhotoTool.Picture && _overlay.Tool != PhotoTool.Picture)
        {
            // 얹을 그림을 먼저 고른다. 고르면 탭이 그림을 놓으면서 다시 부른다.
            _toolButtons[PhotoTool.Picture].IsChecked = false;
            _host.PickPicture();
            return;
        }
        // 사진 위에서 자리를 짚으려면 보이는 것과 사진이 같아야 한다.
        if (tool != PhotoTool.None) _host.Settle();
        if (_overlay.Tool != tool) _overlay.Use(tool);
        foreach (var (each, button) in _toolButtons) button.IsChecked = each == tool;
        ShowOptions(tool);
    }

    /// <summary>사진이나 실행 취소 기록이 바뀌었을 때 단추와 숫자를 맞춘다.</summary>
    public void Refresh(int width, int height, bool canUndo, bool canRedo, bool changed)
    {
        _undo.IsEnabled = canUndo;
        _redo.IsEnabled = canRedo;
        _reset.IsEnabled = changed;
        _aspect = width / (double)height;
        _updating = true;
        _width.Text = width.ToString();
        _height.Text = height.ToString();
        _updating = false;
    }

    /// <summary>미리 보던 색 보정과 기울기를 사진에 적용했거나 버렸을 때 막대를 가운데로 돌린다.</summary>
    public void ClearLevels()
    {
        _updating = true;
        _tilt.Value = 0;
        foreach (var slider in _toneSliders) slider.Value = 0;
        _updating = false;
    }

    private void Preview()
    {
        if (_updating) return;
        var v = _toneSliders.Select(s => Math.Round(s.Value)).ToArray();
        _host.Preview(new Tone(v[0], v[1], v[2], v[3], v[4], v[5]), Math.Round(_tilt.Value, 1), _keepCorners.IsChecked == true);
    }

    private void ResizePhoto()
    {
        if (double.TryParse(_width.Text, out var width) && double.TryParse(_height.Text, out var height) && width >= 1 && height >= 1)
            _host.Apply(PhotoSteps.Resize(width, height));
    }

    private void Follow(TextBox typed, TextBox other, Func<double, double> match)
    {
        if (_updating || !double.TryParse(typed.Text, out var value)) return;
        _updating = true;
        other.Text = Math.Max(1, Math.Round(match(value))).ToString();
        _updating = false;
    }

    private void ShowOptions(PhotoTool tool)
    {
        _options.Children.Clear();
        _options.Margin = new Thickness(0, 4, 0, 0);
        var hint = new TextBlock
        {
            Text = tool == PhotoTool.None ? "도구를 고르면 사진 위에서 바로 고칠 수 있어요. 휠로 확대하고 오른쪽 단추로 끌어 옮겨요." : Tools.First(t => t.Tool == tool).Hint,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _options.Children.Add(hint);
        switch (tool)
        {
            case PhotoTool.Crop:
                var ratios = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                var chips = new List<ToggleButton>();
                foreach (var (name, ratio) in new (string, double?)[] { ("자유", null), ("1:1", 1), ("4:3", 4 / 3.0), ("3:4", 3 / 4.0), ("16:9", 16 / 9.0), ("9:16", 9 / 16.0) })
                {
                    var chip = Chip(name);
                    chip.IsChecked = _overlay.Ratio == ratio;
                    chip.Click += (_, _) =>
                    {
                        foreach (var each in chips) each.IsChecked = each == chip;
                        _overlay.SetRatio(ratio);
                    };
                    chips.Add(chip);
                    ratios.Children.Add(chip);
                }
                _options.Children.Add(ratios);
                _options.Children.Add(_cropSize);
                _options.Children.Add(Finish("이대로 자르기"));
                break;
            case PhotoTool.Mosaic or PhotoTool.Blur:
                Add("세기", _overlay.Strength, v => _overlay.Strength = v);
                break;
            case PhotoTool.Text:
                var words = new TextBox
                {
                    Text = _overlay.Words,
                    AcceptsReturn = true,
                    TextWrapping = TextWrapping.Wrap,
                    MinHeight = 56,
                    Padding = new Thickness(8, 6, 8, 6),
                    Margin = new Thickness(0, 10, 0, 0),
                    FontSize = 14,
                    ToolTip = "사진에 넣을 글",
                };
                Dress(words);
                words.TextChanged += (_, _) => _overlay.Words = words.Text;
                _options.Children.Add(words);
                Colour();
                Add("글씨 크기", _overlay.WordSize, v => _overlay.WordSize = v);
                Check("굵게", _overlay.WordBold, v => _overlay.WordBold = v);
                Check("글씨 뒤에 바탕 깔기", _overlay.WordBack, v => _overlay.WordBack = v);
                Dispatcher.BeginInvoke(words.Focus, System.Windows.Threading.DispatcherPriority.Input);
                break;
            case PhotoTool.Pen or PhotoTool.Arrow:
                Colour();
                Add("굵기", _overlay.Thickness, v => _overlay.Thickness = v);
                break;
            case PhotoTool.Rectangle or PhotoTool.Ellipse:
                Colour();
                Add("굵기", _overlay.Thickness, v => _overlay.Thickness = v);
                Check("안쪽까지 칠하기", _overlay.Filled, v => _overlay.Filled = v);
                break;
            case PhotoTool.Picture:
                Add("투명도", _overlay.PictureOpacity * 100, v =>
                {
                    _overlay.PictureOpacity = v / 100;
                    _overlay.InvalidateVisual();
                }, 5);
                _options.Children.Add(Finish("붙이기"));
                break;
        }

        void Add(string name, double value, Action<double> changed, double from = 1) => _options.Children.Add(Level(name, from, 100, value, changed, showValue: false).Row);
        void Check(string name, bool value, Action<bool> changed)
        {
            var box = new CheckBox { Style = (Style)FindResource("PanelCheck"), Content = name, IsChecked = value, Margin = new Thickness(0, 6, 0, 0) };
            box.Click += (_, _) => changed(box.IsChecked == true);
            _options.Children.Add(box);
        }
        void Colour() => _options.Children.Add(Palette());
        Button Finish(string name)
        {
            var button = new Button { Style = (Style)FindResource("AccentButton"), Content = name, Padding = new Thickness(0, 9, 0, 9), FontSize = 13, Margin = new Thickness(0, 10, 0, 0) };
            button.Click += (_, _) => FinishBox();
            return button;
        }
    }

    /// <summary>자를 네모나 얹은 그림을 그대로 적용하고 도구를 놓는다.</summary>
    public void FinishBox()
    {
        if (_overlay.BoxStep() is not { } step) return;
        Choose(PhotoTool.None);
        _host.Apply(step);
    }

    private WrapPanel Palette()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        var dots = new List<Border>();
        foreach (var color in Swatches)
        {
            var dot = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(2),
                Margin = new Thickness(0, 0, 8, 0),
                Cursor = Cursors.Hand,
                Background = new SolidColorBrush(color),
            };
            dot.MouseLeftButtonUp += (_, _) =>
            {
                _overlay.Ink = color;
                Mark();
            };
            dots.Add(dot);
            row.Children.Add(dot);
        }
        Mark();
        return row;

        void Mark()
        {
            for (var i = 0; i < dots.Count; i++) dots[i].SetResourceReference(BorderBrushProperty, Swatches[i] == _overlay.Ink ? "AccentBrush" : "ChipBorderBrush");
        }
    }

    // ---- 부품

    private TextBlock Title(string text) => new() { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 8) };

    private (FrameworkElement Row, Slider Slider) Level(string name, double from, double to, double value, Action<double> changed, bool showValue = true)
    {
        var label = new TextBlock { Text = name, FontSize = 12 };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var number = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Right };
        number.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        var slider = new Slider { Style = (Style)FindResource("FluentSlider"), Minimum = from, Maximum = to, Value = value, ToolTip = showValue ? $"{name} · 두 번 누르면 0으로 돌아가요" : name };
        slider.ValueChanged += (_, e) =>
        {
            Show(e.NewValue);
            changed(e.NewValue);
        };
        if (showValue) slider.MouseDoubleClick += (_, _) => slider.Value = 0;
        Show(value);
        var row = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { new Grid { Children = { label, number } }, slider } };
        return (row, slider);

        void Show(double v) => number.Text = !showValue || Math.Abs(v) < 0.05 ? "" : to <= 20 ? $"{v:+0.0;-0.0}°" : $"{v:+0;-0}";
    }

    private ToggleButton Chip(string name) => new()
    {
        Style = (Style)FindResource("ChipToggle"),
        Content = name,
        Height = 32,
        Padding = new Thickness(11, 0, 11, 0),
        Margin = new Thickness(0, 0, 6, 6),
    };

    private Button Action(string name, Action run, string? tip = null)
    {
        var button = new Button { Style = (Style)FindResource("TextButton"), Content = name, Height = 32, Padding = new Thickness(11, 0, 11, 0), Margin = new Thickness(0, 0, 6, 6), ToolTip = tip };
        button.Click += (_, _) => run();
        return button;
    }

    private Button Icon(string glyph, string tip, Action run, bool mirrored = false)
    {
        var button = new Button { Style = (Style)FindResource("IconButton"), FontSize = 15, Width = 34, Height = 34, ToolTip = tip };
        button.Content = new TextBlock { Text = glyph, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = mirrored ? new ScaleTransform(-1, 1) : Transform.Identity };
        button.Click += (_, _) => run();
        return button;
    }

    private TextBox Digits(string tip)
    {
        var box = new TextBox { Width = 66, Height = 32, TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, FontSize = 13, MaxLength = 5, ToolTip = tip };
        Dress(box);
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        box.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            ResizePhoto();
        };
        return box;
    }

    private static void Dress(TextBox box)
    {
        box.SetResourceReference(Control.BackgroundProperty, "ChipBrush");
        box.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        box.SetResourceReference(Control.BorderBrushProperty, "ChipBorderBrush");
        box.SetResourceReference(TextBoxBase.CaretBrushProperty, "TextPrimaryBrush");
    }
}
