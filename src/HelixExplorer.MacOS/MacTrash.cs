using System.Text.Json;
using HelixExplorer.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace HelixExplorer.MacOS;

public sealed class MacTrash(MacVolumeProvider volumes, ILogger<MacTrash> logger)
{
    private readonly string _mappingDirectory = Path.Combine(AppPaths.AppData, "trash-mappings");

    internal sealed record Mapping(string Original, string Item, int Device, ulong Inode, long BirthSeconds, long BirthNanoseconds, DateTime DeletedAt);

    internal IEnumerable<string> Roots()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
        foreach (var volume in volumes.GetVolumes())
        {
            if (volume.RootPath == "/")
                continue;
            yield return Path.Combine(volume.RootPath, ".Trashes", MacNative.GetUserId().ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
    }

    internal bool CanMove(string path)
    {
        if (!OperatingSystem.IsMacOS() || !MacNative.Exists(path))
            return false;
        if (Roots().Any(root => path.StartsWith(root + "/", StringComparison.Ordinal) || path == root))
            return false;
        return Roots().Any(root => MacNative.Exists(root) && MacNative.Read(root).Device == MacNative.Read(path).Device)
               || Path.GetFullPath(path).StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + "/", StringComparison.Ordinal);
    }

    internal string Move(string path)
    {
        var original = Path.GetFullPath(path);
        var before = MacNative.Read(original);
        if (Roots().Any(root => original == root || original.StartsWith(root + "/", StringComparison.Ordinal)))
            throw new IOException("The item is already in Trash.");
        Directory.CreateDirectory(_mappingDirectory);
        // Record the original identity first. If publication of the resulting URL fails, a same-volume
        // Trash item can still be reconciled from its inode and birth time during enumeration.
        var pending = new Mapping(original, "", before.Device, before.Inode, before.BirthSeconds, before.BirthNanoseconds, DateTime.UtcNow);
        Save(pending);
        string item;
        try
        {
            item = MacObjectiveC.Trash(original);
        }
        catch
        {
            if (MacNative.Exists(original))
                File.Delete(RecordPath(pending));
            throw;
        }

        if (!MacNative.Exists(item) || MacNative.Exists(original))
            throw new IOException("The Trash operation could not be verified.");
        var state = MacNative.Read(item);
        var mapping = new Mapping(original, item, state.Device, state.Inode, state.BirthSeconds, state.BirthNanoseconds, pending.DeletedAt);
        try
        {
            Save(mapping);
            if (RecordPath(mapping) != RecordPath(pending))
                File.Delete(RecordPath(pending));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The item has already moved and its actual URL is available for this operation's undo.
            logger.LogError(ex, "The item moved to Trash, but the final Trash mapping could not be saved for '{Path}'", original);
        }
        return item;
    }

    private void Save(Mapping mapping)
    {
        var temporary = Path.Combine(_mappingDirectory, $"{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(mapping));
            File.Move(temporary, RecordPath(mapping), overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private string RecordPath(Mapping mapping)
        => Path.Combine(_mappingDirectory, $"{mapping.Device:x}-{mapping.Inode:x}.json");

    internal Mapping? FindMapping(string item)
    {
        if (!MacNative.Exists(item))
            return null;
        var state = MacNative.Read(item);
        var record = Path.Combine(_mappingDirectory, $"{state.Device:x}-{state.Inode:x}.json");
        try
        {
            if (!File.Exists(record))
                return null;
            var mapping = JsonSerializer.Deserialize<Mapping>(File.ReadAllText(record));
            if (mapping is null || mapping.BirthSeconds != state.BirthSeconds || mapping.BirthNanoseconds != state.BirthNanoseconds)
                return null;
            if (mapping.Item == item)
                return mapping;
            return mapping.Item.Length == 0 && !MacNative.Exists(mapping.Original)
                ? mapping with { Item = item }
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning(ex, "Could not read Trash mapping for '{Item}'", item);
            return null;
        }
    }

    internal string? ResolveRestoreDestination(string item, string? destination)
    {
        if (!Roots().Any(root => Path.GetDirectoryName(item) == root) || !MacNative.Exists(item))
            return null;
        destination ??= FindMapping(item)?.Original;
        return destination is not null && Path.IsPathFullyQualified(destination) && !MacNative.Exists(destination)
            ? destination : null;
    }

    internal void RemoveMapping(Mapping? mapping)
    {
        if (mapping is not null)
            File.Delete(RecordPath(mapping));
    }

    internal bool Restore(string item, string? destination)
    {
        try
        {
            var mapping = FindMapping(item);
            destination = ResolveRestoreDestination(item, destination);
            if (destination is null)
                return false;
            var before = MacNative.Read(item);
            if (MacNative.RenameExclusive(item, destination) != 0)
                return false;
            if (MacNative.Exists(item) || !MacNative.Exists(destination))
                return false;
            var restored = MacNative.Read(destination);
            if (restored.Device != before.Device || restored.Inode != before.Inode)
                return false;
            try { RemoveMapping(mapping); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Could not remove the restored Trash mapping for '{Item}'", item);
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Could not restore Trash item '{Item}'", item);
            return false;
        }
    }

    internal void EmptyItem(string item)
    {
        var mapping = FindMapping(item);
        MacNative.Delete(item);
        if (mapping is not null)
            File.Delete(RecordPath(mapping));
    }
}
