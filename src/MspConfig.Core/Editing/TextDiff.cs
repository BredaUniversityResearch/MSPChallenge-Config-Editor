namespace MspConfig.Core.Editing;

public enum DiffKind { Same, Removed, Added, Changed, Skipped }

/// <summary>
/// A row of a side-by-side diff. Same: both sides are the line; Removed: only Left; Added: only Right; Changed: both
/// (a removed and an added line side by side); Skipped: Left says how many unchanged lines are left out.
/// </summary>
public sealed record DiffRow(DiffKind Kind, string? Left, string? Right);

/// <summary>A line diff of two texts (indented JSON), for the before/after of a change.</summary>
public static class TextDiff
{
    // the table of the longest common part is (middle lines)^2; beyond this the middle is shown as removed and added
    private const long MaxCells = 4_000_000;

    public static IReadOnlyList<DiffRow> Compare(string before, string after, int context = 3)
    {
        var a = Lines(before);
        var b = Lines(after);
        var head = 0;
        while (head < a.Length && head < b.Length && a[head] == b[head]) head++;
        var tail = 0;
        while (tail < a.Length - head && tail < b.Length - head && a[^(tail + 1)] == b[^(tail + 1)]) tail++;

        var ops = new List<(DiffKind Kind, string Line)>();
        for (var i = 0; i < head; i++) ops.Add((DiffKind.Same, a[i]));
        Middle(a[head..^tail], b[head..^tail], ops);
        for (var i = a.Length - tail; i < a.Length; i++) ops.Add((DiffKind.Same, a[i]));
        return Collapse(Pair(ops), context);
    }

    private static string[] Lines(string text) =>
        text.Length == 0 ? Array.Empty<string>() : text.TrimEnd('\n').Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

    private static void Middle(string[] a, string[] b, List<(DiffKind, string)> ops)
    {
        if ((long)a.Length * b.Length > MaxCells)
        {
            ops.AddRange(a.Select(l => (DiffKind.Removed, l)));
            ops.AddRange(b.Select(l => (DiffKind.Added, l)));
            return;
        }
        var common = new int[a.Length + 1, b.Length + 1]; // longest common part of a[i..] and b[j..]
        for (var i = a.Length - 1; i >= 0; i--)
            for (var j = b.Length - 1; j >= 0; j--)
                common[i, j] = a[i] == b[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
        int x = 0, y = 0;
        while (x < a.Length && y < b.Length)
        {
            if (a[x] == b[y]) { ops.Add((DiffKind.Same, a[x])); x++; y++; }
            else if (common[x + 1, y] >= common[x, y + 1]) ops.Add((DiffKind.Removed, a[x++]));
            else ops.Add((DiffKind.Added, b[y++]));
        }
        while (x < a.Length) ops.Add((DiffKind.Removed, a[x++]));
        while (y < b.Length) ops.Add((DiffKind.Added, b[y++]));
    }

    // a run of removed lines followed by added ones is shown side by side
    private static List<DiffRow> Pair(List<(DiffKind Kind, string Line)> ops)
    {
        var rows = new List<DiffRow>();
        for (var i = 0; i < ops.Count;)
        {
            if (ops[i].Kind == DiffKind.Same) { rows.Add(new DiffRow(DiffKind.Same, ops[i].Line, ops[i].Line)); i++; continue; }
            var removed = new List<string>();
            var added = new List<string>();
            while (i < ops.Count && ops[i].Kind == DiffKind.Removed) removed.Add(ops[i++].Line);
            while (i < ops.Count && ops[i].Kind == DiffKind.Added) added.Add(ops[i++].Line);
            for (var k = 0; k < Math.Max(removed.Count, added.Count); k++)
            {
                var left = k < removed.Count ? removed[k] : null;
                var right = k < added.Count ? added[k] : null;
                rows.Add(new DiffRow(left != null && right != null ? DiffKind.Changed : left != null ? DiffKind.Removed : DiffKind.Added, left, right));
            }
        }
        return rows;
    }

    // unchanged lines far from a change are replaced by one "N unchanged lines" row
    private static List<DiffRow> Collapse(List<DiffRow> rows, int context)
    {
        var keep = new bool[rows.Count];
        for (var i = 0; i < rows.Count; i++)
            if (rows[i].Kind != DiffKind.Same)
                for (var k = Math.Max(0, i - context); k <= Math.Min(rows.Count - 1, i + context); k++) keep[k] = true;
        if (keep.All(k => !k) && rows.Count > 0) return new List<DiffRow> { new(DiffKind.Skipped, $"{rows.Count} unchanged lines", null) };
        var result = new List<DiffRow>();
        for (var i = 0; i < rows.Count;)
        {
            if (keep[i]) { result.Add(rows[i++]); continue; }
            var start = i;
            while (i < rows.Count && !keep[i]) i++;
            result.Add(new DiffRow(DiffKind.Skipped, $"{i - start} unchanged line{(i - start == 1 ? "" : "s")}", null));
        }
        return result;
    }
}
