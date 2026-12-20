using HelixExplorer.Core.FileSystem;
using HelixExplorer.Core.Infrastructure;
using HelixExplorer.Core.Theming;
using HelixExplorer.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace HelixExplorer.ViewModels.Tests;

public sealed class PortableCompositionTests
{
    [Fact]
    public void AddHelixApplicationServices_shouldProvideIndependentPaneWatchersAndWindowGraphs()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            HeadlessSession.RunOnUiThread(() =>
            {
                var services = HeadlessWindowServices.Create(root);
                services.AddTransient<IFileChangeWatcher, FileChangeWatcherService>();
                using var provider = services.BuildServiceProvider(validateScopes: true);
                using var a = provider.CreateScope();
                using var b = provider.CreateScope();
                var factory = a.ServiceProvider.GetRequiredService<Func<IFileChangeWatcher>>();
                using var first = factory();
                using var second = factory();
                var homeA = a.ServiceProvider.GetRequiredService<HomePageViewModel>();
                var homeB = b.ServiceProvider.GetRequiredService<HomePageViewModel>();

                ReferenceEquals(first, second).Must().BeFalse();
                ReferenceEquals(homeA, homeB).Must().BeFalse();
                ReferenceEquals(homeA, a.ServiceProvider.GetRequiredService<HomePageViewModel>()).Must().BeTrue();
                ReferenceEquals(a.ServiceProvider.GetRequiredService<IAttentionService>(),
                    b.ServiceProvider.GetRequiredService<IAttentionService>()).Must().BeFalse();
                ReferenceEquals(a.ServiceProvider.GetRequiredService<ISystemThemeWatcher>(),
                    b.ServiceProvider.GetRequiredService<ISystemThemeWatcher>()).Must().BeTrue();
            });
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
