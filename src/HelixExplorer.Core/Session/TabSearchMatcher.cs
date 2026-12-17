namespace HelixExplorer.Core.Session;

/// <summary>
/// Matches a tab search query against a tab's visible title, custom label, group name, and pane paths.
/// Every whitespace-separated token in the query must appear in at least one field.
/// </summary>
public static class TabSearchMatcher
{
    public static bool Matches(
        string? query,
        string? title,
        string? label,
        string? groupName,
        string? leftPath,
        string? rightPath)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var span = query.AsSpan().Trim();
        while (!span.IsEmpty)
        {
            var nextSpace = span.IndexOfAny(' ', '\t');
            ReadOnlySpan<char> token;
            if (nextSpace < 0)
            {
                token = span;
                span = ReadOnlySpan<char>.Empty;
            }
            else
            {
                token = span[..nextSpace];
                span = span[(nextSpace + 1)..].TrimStart();
            }

            if (token.IsEmpty)
                continue;

            if (!ContainsToken(title, token)
                && !ContainsToken(label, token)
                && !ContainsToken(groupName, token)
                && !ContainsToken(leftPath, token)
                && !ContainsToken(rightPath, token))
            {
                return false;
            }
        }

        return true;
    }

    private static bool ContainsToken(string? field, ReadOnlySpan<char> token)
        => !string.IsNullOrEmpty(field)
           && field.AsSpan().IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;
}
