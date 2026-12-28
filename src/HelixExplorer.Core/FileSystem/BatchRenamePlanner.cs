using HelixExplorer.Core.Localization;
using System.Globalization;
using System.Text.RegularExpressions;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.FileSystem;

public enum BatchRenameRule
{
    Replace,
    Regex,
    Counter,
    Uppercase,
    Lowercase,
    ModifiedDate,
    Metadata,
    Prefix,
    Suffix,
    Extension
}

public sealed record BatchRenamePreset(
    string Name,
    BatchRenameRule Rule,
    string Pattern,
    string Value,
    bool PreserveExtension);

public sealed record BatchRenameRow(string OriginalName, string ProposedName, FileOperationChange Change, string? Error);

public static class BatchRenamePlanner
{
    public static IReadOnlyList<BatchRenameRow> Plan(
        IReadOnlyList<FileSystemEntry> sources,
        BatchRenamePreset preset,
        StringComparer pathComparer,
        Func<string, bool> isValidName,
        Func<string, bool> exists)
    {
        Regex? regex = preset.Rule == BatchRenameRule.Regex
            ? new Regex(preset.Pattern, RegexOptions.CultureInvariant | RegexOptions.NonBacktracking, TimeSpan.FromMilliseconds(100))
            : null;
        var sourcePaths = sources.Select(source => source.FullPath).ToHashSet(pathComparer);
        var targets = new Dictionary<string, int>(pathComparer);
        var rows = new BatchRenameRow[sources.Count];

        for (var index = 0; index < sources.Count; index++)
        {
            var source = sources[index];
            var nextName = ApplyRule(source, index, preset, regex);
            var valid = isValidName(nextName);
            var target = valid ? Path.Combine(Path.GetDirectoryName(source.FullPath)!, nextName) : string.Empty;
            string? error = null;
            if (!valid)
            {
                error = DomainStrings.Get("InvalidName");
            }
            else if (!targets.TryAdd(target, index))
            {
                error = DomainStrings.Get("DuplicateDestination");
                var previous = targets[target];
                rows[previous] = rows[previous] with { Error = error };
            }
            else if (!sourcePaths.Contains(target) && exists(target))
            {
                error = DomainStrings.Get("DestinationAlreadyExists");
            }

            rows[index] = new BatchRenameRow(source.Name, nextName, new FileOperationChange(source.FullPath, target), error);
        }

        return rows;
    }

    private static string ApplyRule(FileSystemEntry source, int index, BatchRenamePreset preset, Regex? regex)
    {
        var extension = source.IsDirectory ? string.Empty : Path.GetExtension(source.Name);
        var preserve = preset.PreserveExtension && preset.Rule != BatchRenameRule.Extension;
        var name = preserve ? source.Name[..(source.Name.Length - extension.Length)] : source.Name;
        var modified = source.ModifiedUtc.ToLocalTime();
        var next = preset.Rule switch
        {
            BatchRenameRule.Replace => preset.Pattern.Length == 0 ? name : name.Replace(preset.Pattern, preset.Value, StringComparison.Ordinal),
            BatchRenameRule.Regex => regex!.Replace(name, preset.Value),
            BatchRenameRule.Counter => preset.Value + (index + 1).ToString("D3", CultureInfo.InvariantCulture),
            BatchRenameRule.Uppercase => name.ToUpperInvariant(),
            BatchRenameRule.Lowercase => name.ToLowerInvariant(),
            BatchRenameRule.ModifiedDate => name + "-" + modified.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            BatchRenameRule.Metadata => name + "-" + source.SizeBytes.ToString(CultureInfo.InvariantCulture),
            BatchRenameRule.Prefix => preset.Value + name,
            BatchRenameRule.Suffix => name + preset.Value,
            BatchRenameRule.Extension => source.IsDirectory ? source.Name
                : source.Name[..(source.Name.Length - extension.Length)]
                    + (preset.Value.Length == 0 ? string.Empty : "." + preset.Value.TrimStart('.')),
            _ => name
        };

        return preserve ? next + extension : next;
    }
}
