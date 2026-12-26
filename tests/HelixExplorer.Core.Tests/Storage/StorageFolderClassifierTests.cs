using HelixExplorer.Core.Storage;

namespace HelixExplorer.Core.Tests.Storage;

public sealed class StorageFolderClassifierTests
{
    [Fact]
    public void FindDeveloperOutputs_shouldReturnOutermostMatchesLargestFirst()
    {
        var source = new FakeStorageEntrySource()
            .File("Api/bin/api.dll", 50)
            .File("Api/obj/api.cache", 20)
            .File("Web/node_modules/pkg/node_modules/dep/index.js", 90);

        var outputs = StorageFolderClassifier.FindDeveloperOutputs(source.Scan().Root);

        outputs.Select(output => output.Folder.Name).Must().BeEquivalentTo(["node_modules", "bin", "obj"]);
        outputs[0].Folder.TotalBytes.Must().Be(90);
        outputs[0].Kind.Must().Be(DeveloperOutputKind.Dependencies);
    }

    [Theory]
    [InlineData("Tools/bin/run.exe")]
    [InlineData("Archery/target/score.txt")]
    [InlineData("Garden/build/plan.pdf")]
    [InlineData("Post/out/letter.txt")]
    public void FindDeveloperOutputs_shouldIgnoreCommonNames_whenNothingShowsAProject(string file)
    {
        var source = new FakeStorageEntrySource().File(file, 10);

        var outputs = StorageFolderClassifier.FindDeveloperOutputs(source.Scan().Root);

        outputs.Count.Must().Be(0);
    }

    [Fact]
    public void FindEmptyFolders_shouldLeaveOutFoldersThatWereNotFullyRead()
    {
        var source = new FakeStorageEntrySource()
            .Folder("Empty/Nested")
            .Unreadable("Locked")
            .Link("Shortcuts/elsewhere")
            .File("Used/a.txt", 0);

        var folders = StorageFolderClassifier.FindEmptyFolders(source.Scan().Root);

        folders.Single().Name.Must().Be("Empty");
    }
}
