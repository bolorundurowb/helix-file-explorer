namespace HelixExplorer.Core.FileSystem;

/// <summary>Physical path identity and volume semantics supplied by the host platform.</summary>
public interface IPathIdentity
{
    string GetKey(string normalizedPath);
    StringComparison GetComparison(string path);
    bool IsSameVolume(string source, string destination);
}
