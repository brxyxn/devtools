namespace DevTools.Core.JsonViewer;

/// <summary>Flattens the tree into the rows on screen, for <c>&lt;Virtualize&gt;</c>.</summary>
public static class VisibleRows
{
    /// <summary>
    /// The ids of every visible node, top to bottom: the root, then the children of each expanded container.
    /// Collapsed subtrees are skipped in one step, so the cost is the number of visible rows, not the document size.
    /// </summary>
    public static IReadOnlyList<int> Compute(JsonDocumentIndex index, IReadOnlySet<int> expanded)
    {
        var count = index.Nodes.Count;
        var rows = new List<int>();
        var id = 0;
        while (id < count)
        {
            rows.Add(id);
            // Expanded: step into the first child. Collapsed or a scalar: jump past the whole subtree.
            id = index.Nodes[id].IsContainer && expanded.Contains(id) ? id + 1 : index.SubtreeEnd(id);
        }

        return rows;
    }

    /// <summary>
    /// The starting fold: the root and its first two levels open, except containers with more than
    /// <paramref name="maxChildren"/> children, which start closed.
    /// </summary>
    public static HashSet<int> InitialExpansion(JsonDocumentIndex index, int levels = 3, int maxChildren = 100)
    {
        var expanded = new HashSet<int>();
        var id = 0;
        var count = index.Nodes.Count;
        while (id < count)
        {
            var node = index.Nodes[id];
            if (node.IsContainer && node.Depth < levels && node.ChildCount <= maxChildren && node.ChildCount > 0)
            {
                expanded.Add(id);
                id++;
            }
            else
            {
                id = index.SubtreeEnd(id);
            }
        }

        return expanded;
    }

    /// <summary>Every non-empty container (Expand all).</summary>
    public static HashSet<int> All(JsonDocumentIndex index)
    {
        var expanded = new HashSet<int>();
        foreach (var node in index.Nodes)
        {
            if (node.IsContainer && node.ChildCount > 0)
            {
                expanded.Add(node.Id);
            }
        }

        return expanded;
    }
}
