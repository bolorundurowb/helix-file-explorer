namespace HelixExplorer.ViewModels;

public sealed record ToolbarCommandDescriptor(string CommandId, string Label);

public static class ToolbarLayoutCatalog
{
    public static IReadOnlyList<ToolbarCommandDescriptor> DefaultItems { get; } =
    [
        new("file.newFolder", "New folder"),
        new("file.cut", "Cut"),
        new("file.copy", "Copy"),
        new("file.paste", "Paste"),
        new("file.rename", "Rename"),
        new("file.delete", "Delete"),
        new("file.copyPath", "Copy path"),
        new(CommandRegistry.OpenInTerminalId, "Open in Terminal"),
    ];

    public static List<string> NormalizeOrder(IEnumerable<string>? storedOrder)
    {
        var result = new List<string>(DefaultItems.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var valid = DefaultItems.Select(item => item.CommandId).ToHashSet(StringComparer.Ordinal);

        if (storedOrder is not null)
        {
            foreach (var id in storedOrder)
            {
                if (!string.IsNullOrWhiteSpace(id) && valid.Contains(id) && seen.Add(id))
                    result.Add(id);
            }
        }

        foreach (var item in DefaultItems)
        {
            if (seen.Add(item.CommandId))
                result.Add(item.CommandId);
        }

        return result;
    }

    public static string GetLabel(string commandId)
        => DefaultItems.FirstOrDefault(i => string.Equals(i.CommandId, commandId, StringComparison.Ordinal))?.Label
           ?? commandId;
}
