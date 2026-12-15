using ClosedXML.Excel;
using ClosedXML.Parser;

namespace RoboaEditor.Plugin.Excel;

/// <summary>
/// 행·열을 지우기 전에, 지워질 자리를 가리키는 수식 참조를 고쳐 둔다. ClosedXML은 지워지는 자리에 걸친 참조를 바로 앞 행·열로
/// 당겨 버려서, 지운 칸을 가리키던 수식이 엉뚱한 칸을 가리키고 범위가 한 줄 위로 넓어진다. 엑셀은 지운 칸만 가리키던 참조를
/// #REF!로 바꾸고, 범위는 남은 부분으로 줄인다. 여기서 그렇게 되도록 참조의 끝을 지워질 자리 밖으로 옮겨 두면,
/// 그 뒤에 ClosedXML이 하는 자리 옮기기는 엑셀과 같다.
/// </summary>
internal static class DeletedReferences
{
    /// <param name="rows">행을 지우면 true, 열을 지우면 false.</param>
    /// <param name="first">target에서 지울 첫 행·열 번호(1부터).</param>
    /// <param name="last">지울 마지막 행·열 번호.</param>
    public static void Fix(IEnumerable<IXLWorksheet> worksheets, IXLWorksheet target, bool rows, int first, int last)
    {
        foreach (var worksheet in worksheets)
        {
            foreach (var cell in worksheet.CellsUsed(XLCellsUsedOptions.Contents, c => c.HasFormula))
            {
                var visitor = new Visitor(target.Name, rows, first, last);
                string formula;
                try
                {
                    formula = FormulaConverter.ModifyA1(cell.FormulaA1, worksheet.Name, cell.Address.RowNumber, cell.Address.ColumnNumber, visitor);
                }
                catch (ParsingException)
                {
                    continue;
                }
                if (visitor.Changed) cell.FormulaA1 = formula;
            }
        }
    }

    /// <summary>수식을 그대로 다시 쓰되, target 시트를 가리키는 참조만 고친다. 참조를 다루는 두 메서드만 바꿔 끼운다.</summary>
    private sealed class Visitor(string target, bool rows, int first, int last)
        : RefModVisitor, IAstFactory<TransformedSymbol, TransformedSymbol, ModContext>
    {
        private const string Error = "#REF!";

        public bool Changed { get; private set; }

        TransformedSymbol IAstFactory<TransformedSymbol, TransformedSymbol, ModContext>.Reference(
            ModContext context, SymbolRange range, ReferenceArea reference) =>
            Rewrite(context, range, context.Sheet, reference, prefix: "");

        TransformedSymbol IAstFactory<TransformedSymbol, TransformedSymbol, ModContext>.SheetReference(
            ModContext context, SymbolRange range, string sheet, ReferenceArea reference)
        {
            // 시트 이름은 따옴표로 감쌌는지까지 원래 쓴 그대로 둔다.
            var original = context.Formula.AsSpan(range.Start, range.Length);
            var prefix = original[..(original.LastIndexOf('!') + 1)].ToString();
            return Rewrite(context, range, sheet, reference, prefix);
        }

        private TransformedSymbol Rewrite(ModContext context, SymbolRange range, string sheet, ReferenceArea reference, string prefix)
        {
            var (changed, moved) = sheet.Equals(target, StringComparison.OrdinalIgnoreCase) ? Move(reference) : (false, reference);
            if (!changed) return TransformedSymbol.CopyOriginal(context.Formula, range);
            Changed = true;
            return TransformedSymbol.ToText(context.Formula, range, moved is { } area ? prefix + area.GetDisplayStringA1() : Error);
        }

        /// <summary>지워질 자리에 걸친 참조를 고친다. Area가 null이면 참조 전체가 지워지는 것이다.</summary>
        private (bool Changed, ReferenceArea? Area) Move(ReferenceArea reference)
        {
            var (start, end) = (Position(reference.First), Position(reference.Second));
            // 열 전체(B:B) 참조에서 행을 지우는 것처럼, 지우는 방향의 자리가 없는 참조는 그대로다.
            if (start is not { } from || end is not { } to) return (false, reference);
            if (from > to) (from, to) = (to, from);
            var (startInside, endInside) = (from >= first && from <= last, to >= first && to <= last);
            if (!startInside && !endInside) return (false, reference);
            if (startInside && endInside) return (true, null);
            // 시작이 지워지면 지운 자리 바로 다음에서, 끝이 지워지면 바로 앞에서 끝나게 한다.
            var (newFrom, newTo) = (startInside ? last + 1 : from, endInside ? first - 1 : to);
            var swapped = Position(reference.First) > Position(reference.Second);
            return (true, new ReferenceArea(
                With(reference.First, swapped ? newTo : newFrom),
                With(reference.Second, swapped ? newFrom : newTo)));
        }

        private int? Position(RowCol point) => rows
            ? point.RowType == ReferenceAxisType.None ? null : point.RowValue
            : point.ColumnType == ReferenceAxisType.None ? null : point.ColumnValue;

        private RowCol With(RowCol point, int position) => rows
            ? new RowCol(point.RowType, position, point.ColumnType, point.ColumnValue, point.Style)
            : new RowCol(point.RowType, point.RowValue, point.ColumnType, position, point.Style);
    }
}
