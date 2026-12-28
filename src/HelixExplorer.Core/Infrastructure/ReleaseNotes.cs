using System.Text.RegularExpressions;

namespace HelixExplorer.Core.Infrastructure;

public static partial class ReleaseNotes
{
    public static string? Select(string changelog, HelixVersion version)
    {
        using var reader = new StringReader(changelog);
        var notes = new List<string>();
        var found = false;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (found)
                    break;
                found = line.StartsWith($"## [{version}]", StringComparison.Ordinal)
                    || line.Equals($"## {version}", StringComparison.Ordinal);
            }
            else if (found)
                notes.Add(line);
        }

        var body = string.Join('\n', notes).Trim();
        return body.Length == 0 ? null : Format(body);
    }

    public static string Format(string body)
        => LinkPattern().Replace(body, "$1").Replace("### ", string.Empty, StringComparison.Ordinal)
            .Replace("## ", string.Empty, StringComparison.Ordinal).Trim();

    [GeneratedRegex(@"\[([^\]]+)\]\(https?://[^)]+\)")]
    private static partial Regex LinkPattern();
}
