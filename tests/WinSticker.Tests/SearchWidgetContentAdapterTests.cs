using Microsoft.UI.Xaml;
using WinSticker.Contracts;
using WinSticker.Controls.WidgetContents;
using WinSticker.Models;
using WinSticker.Services;

namespace WinSticker.Tests;

public sealed class SearchWidgetContentAdapterTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly SettingsService _settingsService;
    private readonly LocalizationService _localizationService;

    public SearchWidgetContentAdapterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "WinSticker.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _settingsService = new SettingsService(Path.Combine(_tempRoot, "settings"));
        _localizationService = new LocalizationService(_settingsService);
    }

    [Fact]
    public void Adapter_ImplementsIWidgetSurfaceAppearanceSource()
    {
        var config = new WidgetConfig { Id = "search-1", WidgetKind = WidgetKind.Search };
        var adapter = new SearchWidgetContentAdapter(
            config,
            _localizationService,
            _settingsService,
            viewFactory: () => new Microsoft.UI.Xaml.Controls.Grid());

        var source = Assert.IsAssignableFrom<IWidgetSurfaceAppearanceSource>(adapter);

        // Default: FollowSystem
        Assert.Null(source.SurfaceMaterialTypeOverride);
        Assert.Null(source.SurfaceOpacityOverride);
        Assert.False(source.SuppressSurfaceChrome);

        // Transparent
        _settingsService.Settings.Search.SearchSurfaceMaterial = SearchSurfaceMaterialMode.Transparent;
        Assert.Equal(SettingsService.WidgetMaterialTypeNone, source.SurfaceMaterialTypeOverride);
        Assert.Equal(0.0, source.SurfaceOpacityOverride);
        Assert.True(source.SuppressSurfaceChrome);

        // Glass
        _settingsService.Settings.Search.SearchSurfaceMaterial = SearchSurfaceMaterialMode.Glass;
        _settingsService.Settings.Search.SearchSurfaceMaterialOpacity = 0.45;
        Assert.Equal(SettingsService.WidgetMaterialTypeAcrylic, source.SurfaceMaterialTypeOverride);
        Assert.Equal(0.45, source.SurfaceOpacityOverride);
        Assert.False(source.SuppressSurfaceChrome);

        adapter.Dispose();
    }

    [Fact]
    public void Adapter_RaisesSurfaceAppearanceChanged_WhenSettingsChange()
    {
        var config = new WidgetConfig { Id = "search-2", WidgetKind = WidgetKind.Search };
        var adapter = new SearchWidgetContentAdapter(
            config,
            _localizationService,
            _settingsService,
            viewFactory: () => new Microsoft.UI.Xaml.Controls.Grid());

        int eventCount = 0;
        adapter.SurfaceAppearanceChanged += (_, _) => eventCount++;

        _settingsService.NotifyAppearancePreviewNow();
        Assert.True(eventCount >= 1);

        adapter.Dispose();
    }

    [Fact]
    public void SearchMoreFlyout_ExcludesIrrelevantCommandsForSearchWidget()
    {
        string host = File.ReadAllText(TestPaths.FromRepository(
            "src/WinSticker/Views/ContentWidgetWindow.Commands.cs"));

        int searchIndex = host.IndexOf("if (CurrentContent is SearchWidgetContentAdapter)", StringComparison.Ordinal);
        Assert.True(searchIndex >= 0);

        int returnIndex = host.IndexOf("return flyout;", searchIndex, StringComparison.Ordinal);
        Assert.True(returnIndex > searchIndex);

        string searchBlock = host[searchIndex..returnIndex];
        Assert.Contains("SearchWidgetContextMenuBuilder.Append", searchBlock, StringComparison.Ordinal);
        Assert.Contains("WidgetLockMenuBuilder.Create", searchBlock, StringComparison.Ordinal);
        Assert.Contains("WidgetSettingsMenuHelper.CreateMenuItem", searchBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("Common.Rename", searchBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("Widget.StyleMenu.Label", searchBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("WidgetCollapseMenuBuilder.Create", searchBlock, StringComparison.Ordinal);
        Assert.DoesNotContain("WidgetGroupMenuBuilder.Append", searchBlock, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchWidgetContextMenu_SourceFileContainsSurfaceMaterialOptions()
    {
        string builder = File.ReadAllText(TestPaths.FromRepository(
            "src/WinSticker/Services/SearchWidgetContextMenuBuilder.cs"));

        Assert.Contains("RadioMenuFlyoutItem", builder, StringComparison.Ordinal);
        Assert.Contains("Search.Surface.Title", builder, StringComparison.Ordinal);
        Assert.Contains("Search.Surface.Transparent", builder, StringComparison.Ordinal);
        Assert.Contains("Search.Surface.Glass", builder, StringComparison.Ordinal);
        Assert.Contains("Search.Surface.FollowSystem", builder, StringComparison.Ordinal);
    }

    [Fact]
    public void SearchSurfaceKeys_PresentInEveryLocale()
    {
        string stringsDirectory = TestPaths.FromRepository("src/WinSticker/Strings");
        foreach (string path in Directory.EnumerateFiles(stringsDirectory, "*.json"))
        {
            using var stream = File.OpenRead(path);
            using var doc = System.Text.Json.JsonDocument.Parse(stream);
            Assert.True(doc.RootElement.TryGetProperty("Search.Surface.Title", out _), path);
            Assert.True(doc.RootElement.TryGetProperty("Search.Surface.FollowSystem", out _), path);
            Assert.True(doc.RootElement.TryGetProperty("Search.Surface.Transparent", out _), path);
            Assert.True(doc.RootElement.TryGetProperty("Search.Surface.Glass", out _), path);
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch { }
    }
}
