namespace HelixExplorer.Core.FileSystem;

public static class ClipboardCutState
{
    public static bool IsPathCut(IClipboardService clipboard, string path)
    {
        if (clipboard.Current is not { Operation: ClipboardOperation.Cut } payload)
            return false;

        foreach (var cutPath in payload.Paths)
        {
            if (PathUtilities.PathsEqual(cutPath, path))
                return true;
        }

        return false;
    }

}
