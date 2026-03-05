using Adw;
using Gio;
using Gtk;
using Microsoft.Extensions.DependencyInjection;
using NuvaFile.Application.Abstractions;
using NuvaFile.Application.Models;
using NuvaFile.Application.Services;
using NuvaFile.Domain.Interfaces;
using NuvaFile.Infrastructure.AI;
using NuvaFile.Infrastructure.Extraction;
using NuvaFile.Infrastructure.Persistence;

namespace NuvaFile.UI;

internal static class Program
{
    private static MainWindow? _mainWindow;

    public static int Main(string[] args)
    {
        Gio.Module.Initialize();
        Gtk.Module.Initialize();
        Adw.Module.Initialize();
        Adw.Functions.Init();
        Adw.StyleManager.GetDefault().SetColorScheme(Adw.ColorScheme.ForceDark);
        var services = BuildServices();
        var options = services.GetRequiredService<IndexerOptions>();

        var app = Adw.Application.New("com.nuvafile.desktop", ApplicationFlags.FlagsNone);
        app.OnActivate += (_, _) =>
        {
            _mainWindow ??= new MainWindow(app, services, options);
            _mainWindow.Present();
        };

        return app.RunWithSynchronizationContext(args);
    }

    private static IServiceProvider BuildServices()
    {
        var options = new IndexerOptions();
        var services = new ServiceCollection();

        services.AddSingleton(options);
        services.AddScoped<AppDbContext>();
        services.AddSingleton<SearchIndexCache>();
        services.AddSingleton<LocalEmbeddingGenerator>();
        services.AddSingleton<IEmbeddingGenerator, OpenSourceEmbeddingGenerator>();
        services.AddSingleton<IContentExtractor, ContentExtractorPipeline>();
        services.AddScoped<IAssetRepository, SqliteAssetRepository>();
        services.AddScoped<FileIndexingService>();
        services.AddScoped<SemanticSearchService>();

        return services.BuildServiceProvider();
    }
}
