using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using HelixExplorer.Core.Models;
using HelixExplorer.ViewModels.Pane;
using HelixExplorer.Views;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class PaneViewTests
{
    [Theory]
    [InlineData(LayoutMode.List)]
    [InlineData(LayoutMode.Grid)]
    public void InlineRename_shouldAcceptTyping_whenTheLayoutHasChanged(LayoutMode layout)
    {
        var profile = Directory.CreateTempSubdirectory("helix-rename-");
        try
        {
            HeadlessSession.RunOnUiThread(() =>
            {
                using var provider = HeadlessWindowServices.Create(profile.FullName)
                    .BuildServiceProvider(validateScopes: true);
                using var scope = provider.CreateScope();
                using var pane = scope.ServiceProvider.GetRequiredService<IPaneViewModelFactory>().Create();
                var entry = new EntryItemViewModel(new(
                    Path.Combine(profile.FullName, "report.txt"), "report.txt", false, 12, DateTime.MinValue, ".txt"));
                pane.Entries.Add(entry);
                var view = new PaneView { DataContext = pane };
                var window = new Window { Content = view, Width = 900, Height = 600 };
                try
                {
                    window.Show();
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    pane.SetViewMode(layout);
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                    pane.SelectedEntry = entry;

                    pane.BeginRenameCommand.Execute(null);
                    Dispatcher.UIThread.RunJobs();
                    window.KeyTextInput("notes");

                    var editor = view.GetVisualDescendants().OfType<TextBox>()
                        .Single(box => box.IsEffectivelyVisible && ReferenceEquals(box.DataContext, entry));
                    editor.IsKeyboardFocusWithin.Must().BeTrue();
                    entry.RenameText.Must().Be("notes.txt");
                }
                finally
                {
                    pane.CancelRenameCommand.Execute(null);
                    window.Close();
                }
            });
        }
        finally
        {
            profile.Delete(recursive: true);
        }
    }
}
