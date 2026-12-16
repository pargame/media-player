using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RoboaEditor.Core;

namespace RoboaEditor.App;

/// <summary>
/// 표에서 할 수 있는 일의 목록. 위쪽 도구 막대, 오른쪽 클릭 메뉴, 단축키가 모두 이 목록에서 나오므로, 기능을 더할 때는 여기에 명령 하나를 더한다.
/// 서식·병합·시트처럼 엑셀 파일에만 담기는 것은 CSV에서는 목록에 넣지 않는다.
/// </summary>
public partial class ViewerPane
{
    private const string ClipboardGroup = "복사", LinesGroup = "행과 열", DataGroup = "데이터";
    private const double DefaultFontSize = 11;

    private static readonly double[] FontSizes = [8, 9, 10, 11, 12, 14, 16, 18, 20, 22, 24, 28, 36, 48, 72];

    private static readonly (string Name, string Format)[] NumberFormats =
    [
        ("일반", ""), ("숫자 (1,234)", "#,##0"), ("소수 (1,234.00)", "#,##0.00"), ("통화 (₩1,234)", "\"₩\"#,##0"), ("백분율 (12%)", "0%"),
        ("날짜 (2026-01-31)", "yyyy-mm-dd"), ("날짜 (2026년 1월 31일)", "yyyy\"년\" m\"월\" d\"일\""), ("시간 (13:30)", "h:mm"), ("글자 그대로", "@"),
    ];

    private static readonly (string Name, string Function)[] Functions =
        [("합계", "SUM"), ("평균", "AVERAGE"), ("개수", "COUNT"), ("최댓값", "MAX"), ("최솟값", "MIN")];

    private static readonly Lazy<List<string>> FontNames = new(() => Fonts.SystemFontFamilies
        .Select(f => f.FamilyNames.TryGetValue(System.Windows.Markup.XmlLanguage.GetLanguage("ko-kr"), out var korean) ? korean : f.Source)
        // 한글 이름의 글꼴을 먼저 보인다.
        .Distinct().OrderBy(name => name[0] < '가').ThenBy(name => name, StringComparer.CurrentCulture).ToList());

    private IReadOnlyList<CommandGroup> _tableCommands = [];
    private CommandBar? _tableBar;
    // 마지막에 고른 색. 아이콘 아래 줄에 보인다.
    private string _inkChoice = "#D32F2F", _fillChoice = "#FFEE93";
    private CellEdge _borderEdge = new(CellLine.Thin);
    // 서식 복사를 눌러 두고 칠할 칸을 고르기를 기다리는 중이면 그 서식.
    private CellStyle? _painter;

    private void BuildTableBar(TableEditor table)
    {
        _tableCommands = TableCommands(table);
        TableBarHost.Content = _tableBar = new CommandBar(_tableCommands.Where(g => g.Name != ClipboardGroup).ToList());
    }

    private void ClearTableBar()
    {
        TableBarHost.Content = _tableBar = null;
        _tableCommands = [];
        _painter = null;
    }

    private List<CommandGroup> TableCommands(TableEditor table)
    {
        const ModifierKeys ctrl = ModifierKeys.Control, shift = ModifierKeys.Shift;
        var groups = new List<CommandGroup>
        {
            new("되돌리기",
            [
                new("실행 취소", () => table.Undo()) { Glyph = "", CanRun = () => table.CanUndo, Shortcuts = [new(Key.Z, ctrl)] },
                new("다시 실행", () => table.Redo()) { Glyph = "", CanRun = () => table.CanRedo, Shortcuts = [new(Key.Y, ctrl), new(Key.Z, ctrl | shift)] },
            ]),
            new(ClipboardGroup,
            [
                new("잘라내기", () => CopySelection(cut: true)) { CanRun = () => BlockOf(SelectedPositions()) is not null },
                new("복사", () => CopySelection(cut: false)) { CanRun = () => BlockOf(SelectedPositions()) is not null },
                new("붙여넣기", PasteIntoTable) { Shortcuts = [new(Key.V, ctrl)] },
            ]),
        };
        if (table.Formatted) groups.AddRange([FontCommands(), AlignCommands(), NumberCommands()]);

        var columns = new List<Command>
        {
            Do("왼쪽에 열 추가", () => InsertColumnsAtSelection(right: false)),
            Do("오른쪽에 열 추가", () => InsertColumnsAtSelection(right: true)),
            Do("열 삭제", DeleteSelectedColumns),
        };
        if (table.Formatted) columns.Add(Do("열 너비를 내용에 맞추기", FitSelectedColumns));
        groups.Add(new(LinesGroup,
        [
            new("행")
            {
                Items =
                [
                    Do("위에 행 추가", () => InsertRowsAtSelection(below: false)),
                    Do("아래에 행 추가", () => InsertRowsAtSelection(below: true), new(Key.OemPlus, ctrl), new(Key.OemPlus, ctrl | shift), new(Key.Add, ctrl)),
                    Do("행 삭제", DeleteSelectedRows, new(Key.OemMinus, ctrl), new(Key.Subtract, ctrl)),
                ],
            },
            new("열") { Items = columns },
        ]));

        List<Command> clear = [Do("내용 지우기", ClearSelectedCells, new Shortcut(Key.Delete))];
        if (table.Formatted)
            clear.AddRange(
            [
                Do("서식 지우기", () => ApplyStyle(new() { Clear = true })),
                Do("내용과 서식 지우기", () =>
                {
                    ClearSelectedCells();
                    ApplyStyle(new() { Clear = true });
                }),
            ]);
        groups.Add(new(DataGroup,
        [
            new("함수 넣기") { Label = () => "∑", Items = Functions.Select(f => Do(f.Name, () => InsertFunction(f.Function))).ToList() },
            new("정렬") { Items = [Do("오름차순 정렬", () => SortSelection(descending: false)), Do("내림차순 정렬", () => SortSelection(descending: true))] },
            new("채우기")
            {
                Items = [Do("아래로 채우기", () => FillSelection(down: true), new Shortcut(Key.D, ctrl)), Do("오른쪽으로 채우기", () => FillSelection(down: false), new Shortcut(Key.R, ctrl))],
            },
            new("지우기") { Items = clear },
        ]));
        return groups;
    }

    private CommandGroup FontCommands()
    {
        const ModifierKeys ctrl = ModifierKeys.Control;
        Command Border(string name, BorderPlace place) => Do(name, () => ForSelection((sheet, range) => sheet.SetBorder(range, place, _borderEdge)));
        Command Line(string name, CellLine line) => new(name, () => _borderEdge = _borderEdge with { Line = line }) { IsOn = () => _borderEdge.Line == line };
        Command Size(double size) => new($"{size:0.#}", Committed(() => ApplyStyle(new() { Size = size == DefaultFontSize ? 0 : size })))
        {
            IsOn = () => (CurrentStyle.Size ?? DefaultFontSize) == size,
        };
        return new("글꼴",
        [
            new("서식 복사 · 누르고 나서 칠할 칸을 고르세요", () => _painter = _painter is null ? CurrentStyle : null) { Glyph = "", IsOn = () => _painter is not null },
            new("글꼴")
            {
                Width = 92,
                Label = () => CurrentStyle.Font ?? "기본 글꼴",
                Panel = close => PickList(["", .. FontNames.Value], font => font.Length == 0 ? "기본 글꼴" : font, font => ApplyStyle(new() { Font = font }), close),
            },
            new("글자 크기") { Width = 42, Label = () => $"{CurrentStyle.Size ?? DefaultFontSize:0.#}", Items = FontSizes.Select(Size).ToList() },
            Switch("굵게", "", s => s.Bold, on => new() { Bold = on }, new Shortcut(Key.B, ctrl)),
            Switch("기울임", "", s => s.Italic, on => new() { Italic = on }, new Shortcut(Key.I, ctrl)),
            Switch("밑줄", "", s => s.Underline, on => new() { Underline = on }, new Shortcut(Key.U, ctrl)),
            Switch("취소선", "", s => s.Strike, on => new() { Strike = on }, new Shortcut(Key.D5, ctrl)),
            new("글자 색")
            {
                Glyph = "",
                Underline = () => Swatch(_inkChoice),
                Panel = close => Palette("자동", color => ApplyStyle(new() { Color = _inkChoice = color }), close),
            },
            new("채우기 색")
            {
                Glyph = "",
                Underline = () => Swatch(_fillChoice),
                Panel = close => Palette("채우기 없음", color => ApplyStyle(new() { Fill = _fillChoice = color }), close),
            },
            new("테두리")
            {
                Items =
                [
                    Border("모두", BorderPlace.All), Border("바깥쪽", BorderPlace.Outside), Border("위쪽", BorderPlace.Top), Border("아래쪽", BorderPlace.Bottom),
                    Border("왼쪽", BorderPlace.Left), Border("오른쪽", BorderPlace.Right), Border("없음", BorderPlace.None),
                    new("선 모양")
                    {
                        Items = [Line("가는 선", CellLine.Thin), Line("중간 선", CellLine.Medium), Line("굵은 선", CellLine.Thick), Line("점선", CellLine.Dashed), Line("두 줄", CellLine.Double)],
                    },
                ],
            },
        ]);
    }

    private CommandGroup AlignCommands()
    {
        Command Across(string name, string glyph, CellAlign align) =>
            Switch(name, glyph, s => s.Align == align, on => new() { Align = on ? align : CellAlign.General });
        Command Down(string name, CellVertical vertical) =>
            new(name, Committed(() => ApplyStyle(new() { Vertical = vertical }))) { IsOn = () => CurrentStyle.Vertical == vertical };
        return new("맞춤",
        [
            Across("왼쪽 맞춤", "", CellAlign.Left), Across("가운데 맞춤", "", CellAlign.Center), Across("오른쪽 맞춤", "", CellAlign.Right),
            new("세로 맞춤") { Label = () => "세로", Items = [Down("위", CellVertical.Top), Down("가운데", CellVertical.Center), Down("아래", CellVertical.Bottom)] },
            Switch("줄 바꿈", null, s => s.Wrap, on => new() { Wrap = on }),
            new("병합", Committed(ToggleMerge)) { IsOn = () => CurrentMerge is not null, CanRun = () => CurrentMerge is not null || TableView.SelectedCells.Count > 1 },
        ]);
    }

    private CommandGroup NumberCommands()
    {
        const ModifierKeys both = ModifierKeys.Control | ModifierKeys.Shift;
        Command Format(string name, string format) => new(name, Committed(() => ApplyStyle(new() { NumberFormat = format }))) { IsOn = () => CurrentStyle.NumberFormat == format };
        Command Shift(string name, string label, int by) =>
            new(name, Committed(() => ApplyStyle(new() { NumberFormat = ShiftDecimals(CurrentStyle.NumberFormat, by) }))) { Label = () => label };
        // "숫자 (1,234)"에서 앞 이름만 단추에 보인다.
        string Current() => NumberFormats.FirstOrDefault(f => f.Format == CurrentStyle.NumberFormat).Name?.Split(" (")[0] ?? "사용자 지정";
        return new("표시 형식",
        [
            new("표시 형식") { Width = 78, Label = Current, Items = NumberFormats.Select(f => Format(f.Name, f.Format)).ToList() },
            new("천 단위 쉼표", Committed(() => ApplyStyle(new() { NumberFormat = "#,##0" }))) { Label = () => ",", Shortcuts = [new(Key.D1, both)] },
            new("백분율", Committed(() => ApplyStyle(new() { NumberFormat = "0%" }))) { Label = () => "%", Shortcuts = [new(Key.D5, both)] },
            Shift("소수 자리 늘리기", ".0+", 1), Shift("소수 자리 줄이기", ".0−", -1),
        ]);
    }

    private Command Do(string name, Action run, params Shortcut[] keys) => new(name, Committed(run)) { Shortcuts = keys };

    /// <summary>켜고 끄는 서식. 지금 칸의 상태를 뒤집어 고른 칸 전부에 준다.</summary>
    private Command Switch(string name, string? glyph, Func<CellStyle, bool> read, Func<bool, CellStyleChange> change, params Shortcut[] keys) =>
        new(name, Committed(() => ApplyStyle(change(!read(CurrentStyle))))) { Glyph = glyph, IsOn = () => read(CurrentStyle), Shortcuts = keys };

    // 치고 있던 글자를 먼저 넣고, 한 명령이 바꾼 것을 실행 취소 한 번으로 묶는다.
    private Action Committed(Action run) => () =>
    {
        if (_table is not { } table) return;
        CommitTableInput();
        table.Batch(run);
    };

    // ---- 펼침 판

    private static Brush? Swatch(string color) => color.Length == 0 ? null : new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));

    private Action Picked(Action pick, Action close) => () =>
    {
        close();
        Committed(pick)();
        _tableBar?.Refresh();
    };

    private UIElement Palette(string none, Action<string> pick, Action close) => new ColorPalette(none, color => Picked(() => pick(color), close)());

    private UIElement PickList(IEnumerable<string> fonts, Func<string, string> name, Action<string> pick, Action close)
    {
        var list = new StackPanel();
        foreach (var font in fonts)
        {
            var text = new TextBlock { Text = name(font), FontSize = 13, FontFamily = font.Length == 0 ? (FontFamily)FindResource("TextFont") : new FontFamily(font) };
            var item = new Button { Style = (Style)FindResource("BarButton"), HorizontalContentAlignment = HorizontalAlignment.Left, MinWidth = 200, Content = text };
            item.Click += (_, _) => Picked(() => pick(font), close)();
            list.Children.Add(item);
        }
        var scroll = new ScrollViewer { Content = list, MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        scroll.Resources.Add(typeof(ScrollBar), new Style(typeof(ScrollBar), (Style)FindResource("ThinScrollBar")));
        return scroll;
    }

    // ---- 시트

    private void OnAddSheetClick(object sender, RoutedEventArgs e) => Committed(() =>
    {
        if (_table is { } table) ShowSheet(table.AddSheet((_sheet?.Index ?? table.Sheets.Count - 1) + 1));
    })();

    private void RenameSheet(TableSheetEditor sheet)
    {
        if (_table is not { } table) return;
        if (AskDialog.Prompt(Host, "시트 이름 바꾸기", sheet.Name, "바꾸기", name => table.SheetNameProblem(name, sheet)) is { } name) table.RenameSheet(sheet, name);
    }

    private void DeleteSheet(TableSheetEditor sheet)
    {
        if (_table is not { } table) return;
        var index = sheet.Index;
        if (!table.DeleteSheet(sheet)) ShowStatus("마지막 시트는 지울 수 없어요");
        else ShowSheet(table.Sheets[Math.Min(index, table.Sheets.Count - 1)]);
    }

    private void OnSheetTabsRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_table is not { Formatted: true } || (e.OriginalSource as FrameworkElement)?.DataContext is not TableSheetEditor sheet) return;
        e.Handled = true;
        ShowSheet(sheet);
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };
        menu.Fill(
        [
            new("시트",
            [
                new("시트 추가", () => OnAddSheetClick(this, new())),
                new("이름 바꾸기", () => RenameSheet(sheet)),
                new("시트 삭제", () => DeleteSheet(sheet)) { CanRun = () => _table?.Sheets.Count > 1 },
            ]),
        ]);
        menu.IsOpen = true;
    }

    private void OnSheetTabsDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_table is { Formatted: true } && (e.OriginalSource as FrameworkElement)?.DataContext is TableSheetEditor sheet) RenameSheet(sheet);
    }
}
