namespace MspConfig.Core.Documents;

/// <summary>A folder or a file in the tree view. Files carry their entry.</summary>
public sealed class TreeNode(string name, string path, FileEntry? file)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public FileEntry? File { get; } = file;
    public bool IsFolder => File == null;
    public List<TreeNode> Children { get; } = new();
}

public static class ConfigTree
{
    /// <summary>Folders first, then files, each ordinal ignoring case; empty folders do not exist (only files are listed).</summary>
    public static TreeNode Build(ConfigSet set)
    {
        var root = new TreeNode("", "", null);
        foreach (var e in set.Entries)
        {
            var node = root;
            var parts = e.Path.Split('/');
            for (var i = 0; i < parts.Length - 1; i++)
            {
                var folderPath = string.Join('/', parts.Take(i + 1));
                var next = node.Children.FirstOrDefault(c => c.IsFolder && c.Name == parts[i]);
                if (next == null) node.Children.Add(next = new TreeNode(parts[i], folderPath, null));
                node = next;
            }
            node.Children.Add(new TreeNode(parts[^1], e.Path, e));
        }
        Sort(root);
        return root;
    }

    private static void Sort(TreeNode n)
    {
        n.Children.Sort((a, b) => a.IsFolder != b.IsFolder
            ? (a.IsFolder ? -1 : 1)
            : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase) is var c and not 0 ? c : string.CompareOrdinal(a.Name, b.Name));
        foreach (var c in n.Children) Sort(c);
    }
}
