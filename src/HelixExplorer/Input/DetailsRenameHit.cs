using Avalonia.Controls;

namespace HelixExplorer.Input;

/// <summary>
/// Details click-to-rename is limited to the icon and file name. Other columns share the row
/// DataContext, so a press on Date modified, Type or Size would otherwise look like a name click.
/// </summary>
public static class DetailsRenameHit
{
    public const string FileNameHitClass = "detailsNameHit";

    public static bool IsFileNameHit(object? source)
    {
        for (var control = source as Control; control is not null; control = control.Parent as Control)
        {
            if (control.Classes.Contains(FileNameHitClass))
                return true;
        }

        return false;
    }
}
