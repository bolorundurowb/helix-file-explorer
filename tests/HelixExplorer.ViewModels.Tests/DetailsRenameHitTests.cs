using Avalonia.Controls;
using HelixExplorer.Input;

namespace HelixExplorer.ViewModels.Tests;

public sealed class DetailsRenameHitTests
{
    [Fact]
    public void IsFileNameHit_shouldReturnTrue_whenTheSourceIsInsideTheNameArea()
    {
        var hit = HeadlessSession.RunOnUiThread(() =>
        {
            var name = new TextBlock { Text = "report.txt" };
            var area = new Grid();
            area.Classes.Add(DetailsRenameHit.FileNameHitClass);
            area.Children.Add(name);
            _ = new Border { Child = area };

            return DetailsRenameHit.IsFileNameHit(name);
        });

        hit.Must().BeTrue();
    }

    [Fact]
    public void IsFileNameHit_shouldReturnTrue_whenTheSourceIsTheNameArea()
    {
        var hit = HeadlessSession.RunOnUiThread(() =>
        {
            var area = new Grid();
            area.Classes.Add(DetailsRenameHit.FileNameHitClass);
            return DetailsRenameHit.IsFileNameHit(area);
        });

        hit.Must().BeTrue();
    }

    [Fact]
    public void IsFileNameHit_shouldReturnFalse_whenTheSourceIsOutsideTheNameArea()
    {
        var hit = HeadlessSession.RunOnUiThread(() =>
        {
            var size = new TextBlock { Text = "12 B" };
            _ = new Border { Child = size };

            return DetailsRenameHit.IsFileNameHit(size);
        });

        hit.Must().BeFalse();
    }

    [Fact]
    public void IsFileNameHit_shouldReturnFalse_whenTheSourceIsNull()
    {
        DetailsRenameHit.IsFileNameHit(null).Must().BeFalse();
    }
}
