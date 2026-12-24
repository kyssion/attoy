using System.Text;

namespace Attoy.Terminal;

/// <summary>Normalized text selection in logical line coordinates (scrollback then screen).</summary>
public readonly record struct TerminalSelection(int StartRow, int StartColumn, int EndRow, int EndColumn)
{
    public static TerminalSelection Create(int anchorRow, int anchorColumn, int focusRow, int focusColumn)
    {
        if (anchorRow < focusRow || (anchorRow == focusRow && anchorColumn <= focusColumn))
            return new(anchorRow, anchorColumn, focusRow, focusColumn);
        return new(focusRow, focusColumn, anchorRow, anchorColumn);
    }

    public bool IsEmpty => StartRow == EndRow && StartColumn == EndColumn;

    /// <summary>Extracts selected text; trailing blanks are trimmed per line, wide cells copied whole.</summary>
    public string ExtractText(Attoy.Terminal.TerminalEmulator term)
    {
        var total = term.TotalLines;
        var startRow = Math.Clamp(StartRow, 0, Math.Max(0, total - 1));
        var endRow = Math.Clamp(EndRow, 0, Math.Max(0, total - 1));
        if (startRow > endRow || term.Columns == 0) return string.Empty;
        var sb = new StringBuilder();
        for (var row = startRow; row <= endRow; row++)
        {
            if (row > startRow) sb.Append('\n');
            var line = term.GetLogicalLine(row);
            var from = row == StartRow ? StartColumn : 0;
            var to = row == EndRow ? EndColumn : int.MaxValue;
            var lineText = new StringBuilder();
            for (var col = 0; col < line.Count; col++)
            {
                var cell = line[col];
                if (cell.IsContinuation) continue;
                var width = Math.Max(1, cell.Width);
                if (col <= to && col + width - 1 >= from)
                    lineText.Append(cell.Text);
            }
            sb.Append(lineText.ToString().TrimEnd(' '));
        }
        return sb.ToString();
    }
}
