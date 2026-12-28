using HelixExplorer.Localization;
namespace HelixExplorer.ViewModels;

public sealed record ToolbarCommandDescriptor(string CommandId, string Label);

public static class ToolbarLayoutCatalog
{
    public static IReadOnlyList<ToolbarCommandDescriptor> DefaultItems { get; } =
    [
        new("file.newFolder", UiStrings.Get("NewFolder")),
        new("file.cut", UiStrings.Get("Cut")),
        new("file.copy", UiStrings.Get("Copy")),
        new("file.paste", UiStrings.Get("Paste")),
        new("file.rename", UiStrings.Get("Rename")),
        new("file.delete", UiStrings.Get("Delete")),
        new("file.copyPath", UiStrings.Get("CopyPath")),
        new(CommandRegistry.OpenInTerminalId, UiStrings.Get("OpenInTerminal")),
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
