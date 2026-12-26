namespace HelixExplorer.Core.Storage;

public enum DeveloperOutputKind
{
    Dependencies,
    BuildOutput,
    ToolCache,
}

public readonly record struct DeveloperOutput(StorageFolder Folder, DeveloperOutputKind Kind);

/// <summary>
/// Finds folders of interest in a finished or cancelled scan. It works from folder names and structure only,
/// so changing a rule never affects how the tree is walked.
/// </summary>
public static class StorageFolderClassifier
{
    private static readonly Dictionary<string, DeveloperOutputKind> KnownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["node_modules"] = DeveloperOutputKind.Dependencies,
        ["bower_components"] = DeveloperOutputKind.Dependencies,
        [".venv"] = DeveloperOutputKind.Dependencies,
        ["obj"] = DeveloperOutputKind.BuildOutput,
        [".next"] = DeveloperOutputKind.BuildOutput,
        [".nuxt"] = DeveloperOutputKind.BuildOutput,
        [".svelte-kit"] = DeveloperOutputKind.BuildOutput,
        ["DerivedData"] = DeveloperOutputKind.BuildOutput,
        ["__pycache__"] = DeveloperOutputKind.ToolCache,
        [".gradle"] = DeveloperOutputKind.ToolCache,
        [".mypy_cache"] = DeveloperOutputKind.ToolCache,
        [".parcel-cache"] = DeveloperOutputKind.ToolCache,
        [".pytest_cache"] = DeveloperOutputKind.ToolCache,
        [".turbo"] = DeveloperOutputKind.ToolCache,
    };

    /// <summary>Returns the outermost matches, largest first, so nested outputs are not counted twice.</summary>
    public static IReadOnlyList<DeveloperOutput> FindDeveloperOutputs(StorageFolder root)
    {
        var matches = new List<DeveloperOutput>();
        VisitDescendants(root, folder =>
        {
            if (Classify(folder) is not { } kind)
                return true;

            matches.Add(new DeveloperOutput(folder, kind));
            return false;
        });
        matches.Sort((left, right) => right.Folder.TotalBytes.CompareTo(left.Folder.TotalBytes));
        return matches;
    }

    /// <summary>Returns the outermost folders whose whole subtree holds no files.</summary>
    public static IReadOnlyList<StorageFolder> FindEmptyFolders(StorageFolder root)
    {
        var matches = new List<StorageFolder>();
        VisitDescendants(root, folder =>
        {
            if (!folder.IsEmpty)
                return true;

            matches.Add(folder);
            return false;
        });
        return matches;
    }

    private static DeveloperOutputKind? Classify(StorageFolder folder)
    {
        if (KnownNames.TryGetValue(folder.Name, out var kind))
            return kind;

        // These names are also used for ordinary folders, so ask for evidence from the surrounding project.
        var isBuildOutput = folder.Name.ToLowerInvariant() switch
        {
            "bin" => HasChild(folder.Parent, "obj"),
            "target" => HasChild(folder, "debug") || HasChild(folder, "release") || HasChild(folder, "classes"),
            "build" => HasChild(folder.Parent, ".gradle") || HasChild(folder.Parent, "node_modules"),
            "dist" or "out" => HasChild(folder.Parent, "node_modules"),
            _ => false,
        };
        return isBuildOutput ? DeveloperOutputKind.BuildOutput : null;
    }

    private static bool HasChild(StorageFolder? folder, string name)
    {
        if (folder is null)
            return false;

        foreach (var child in folder.Children)
        {
            if (string.Equals(child.Name, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static void VisitDescendants(StorageFolder root, Func<StorageFolder, bool> shouldDescend)
    {
        var pending = new Stack<StorageFolder>(root.Children);
        while (pending.TryPop(out var folder))
        {
            if (!shouldDescend(folder))
                continue;

            foreach (var child in folder.Children)
                pending.Push(child);
        }
    }
}
