using WinSticker.Models;
using Microsoft.UI.Xaml.Controls;

namespace WinSticker.Services;

internal static class SearchWidgetContextMenuBuilder
{
    private static readonly SearchSurfaceMaterialMode[] SurfaceMaterials =
    [
        SearchSurfaceMaterialMode.FollowSystem,
        SearchSurfaceMaterialMode.Transparent,
        SearchSurfaceMaterialMode.Glass
    ];

    public static void Append(
        MenuFlyout flyout,
        SettingsService settingsService,
        LocalizationService localizationService)
    {
        ArgumentNullException.ThrowIfNull(flyout);
        ArgumentNullException.ThrowIfNull(settingsService);
        ArgumentNullException.ThrowIfNull(localizationService);

        flyout.Items.Add(CreateSurfaceMaterialMenu(settingsService, localizationService));
        flyout.Items.Add(new MenuFlyoutSeparator());
    }

    private static MenuFlyoutSubItem CreateSurfaceMaterialMenu(
        SettingsService settingsService,
        LocalizationService localizationService)
    {
        var menu = new MenuFlyoutSubItem
        {
            Text = localizationService.T("Search.Surface.Title"),
            Icon = new FontIcon { Glyph = "\uE790" }
        };

        SearchSurfaceMaterialMode currentMode = settingsService.Settings.Search.SearchSurfaceMaterial;

        foreach (SearchSurfaceMaterialMode mode in SurfaceMaterials)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = localizationService.T(GetSurfaceMaterialTextKey(mode)),
                GroupName = "SearchSurfaceMaterial",
                IsChecked = currentMode == mode
            };
            item.Click += (_, _) =>
            {
                if (settingsService.Settings.Search.SearchSurfaceMaterial != mode)
                {
                    settingsService.Settings.Search.SearchSurfaceMaterial = mode;
                    _ = RunAsync(async () =>
                    {
                        await settingsService.SaveAsync();
                        settingsService.NotifyAppearancePreviewNow();
                    });
                }
            };
            menu.Items.Add(item);
        }

        return menu;
    }

    private static string GetSurfaceMaterialTextKey(SearchSurfaceMaterialMode mode) =>
        mode switch
        {
            SearchSurfaceMaterialMode.Transparent => "Search.Surface.Transparent",
            SearchSurfaceMaterialMode.Glass => "Search.Surface.Glass",
            _ => "Search.Surface.FollowSystem"
        };

    private static async Task RunAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            App.Log($"[SearchContextMenu] Command failed: {ex}");
        }
    }
}
