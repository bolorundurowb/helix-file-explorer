using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Models;

namespace HelixExplorer.Core.Tests;

public sealed class BatchRenamePlannerTests
{
    [Fact]
    public void Plan_shouldRejectBothRows_whenTheyShareADestination()
    {
        FileSystemEntry[] entries =
        [
            new(Path.Combine("work", "a.txt"), "a.txt", false, 1, default, ".txt"),
            new(Path.Combine("work", "b.txt"), "b.txt", false, 2, default, ".txt"),
        ];
        var preset = new BatchRenamePreset("", BatchRenameRule.Regex, ".", "x", true);

        var rows = BatchRenamePlanner.Plan(entries, preset, StringComparer.OrdinalIgnoreCase, _ => true, _ => false);

        rows[0].ProposedName.Must().Be("x.txt");
        rows[0].Error.Must().Be("Duplicate destination");
        rows[1].Error.Must().Be("Duplicate destination");
    }
}
