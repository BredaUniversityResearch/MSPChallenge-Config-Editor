using MspConfig.Core.Editing;

namespace MspConfig.Core.Tests;

public class TextDiffTests
{
    private static string Show(IReadOnlyList<DiffRow> rows) => string.Join("|", rows.Select(r => $"{r.Kind}:{r.Left}>{r.Right}"));

    [Fact]
    public void A_changed_line_is_shown_side_by_side_and_far_away_lines_are_folded()
    {
        var before = string.Join("\n", Enumerable.Range(1, 12).Select(i => "line" + i));
        var after = before.Replace("line6", "six");
        var rows = TextDiff.Compare(before, after, context: 2);
        Assert.Equal("Skipped:3 unchanged lines>|Same:line4>line4|Same:line5>line5|Changed:line6>six|Same:line7>line7|Same:line8>line8|Skipped:4 unchanged lines>",
            Show(rows));
    }

    [Fact]
    public void Added_and_removed_lines_and_nothing_to_compare()
    {
        Assert.Equal("Same:a>a|Changed:b>c", Show(TextDiff.Compare("a\nb", "a\nc")));
        Assert.Equal("Same:a>a|Removed:b>", Show(TextDiff.Compare("a\nb", "a")));
        Assert.Equal("Added:>x", Show(TextDiff.Compare("", "x")));
        Assert.Equal("Removed:x>", Show(TextDiff.Compare("x", "")));
        Assert.Equal("Skipped:2 unchanged lines>", Show(TextDiff.Compare("a\nb", "a\nb")));
    }

    [Fact]
    public void An_inserted_line_does_not_shift_the_lines_after_it()
    {
        var rows = TextDiff.Compare("{\n  \"a\": 1,\n  \"c\": 3\n}", "{\n  \"a\": 1,\n  \"b\": 2,\n  \"c\": 3\n}");
        Assert.Equal(1, rows.Count(r => r.Kind != DiffKind.Same && r.Kind != DiffKind.Skipped));
        Assert.Contains(rows, r => r.Kind == DiffKind.Added && r.Right == "  \"b\": 2,");
    }
}
