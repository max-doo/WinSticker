using WinSticker.Helpers;
using WinSticker.Models;
using WinSticker.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace WinSticker.Controls;

/// <summary>Localized view item for the emoji category strip.</summary>
public sealed record WidgetEmojiCategoryOption(string Id, string Label, string[] Emojis);

/// <summary>Localized view item for preset icons (categories and sticker types).</summary>
public sealed record WidgetPresetIconOption(string Kind, string Label, ImageSource IconSource);

/// <summary>
/// Per-widget title-icon picker: preset palette (desktop categories + sticker kinds),
/// emoji palette (categories + recent), and a custom image entry, with instant apply
/// and a restore-default action. Hosted inside a flyout; the system file picker cannot
/// live inside a light-dismiss flyout, so the image request is delegated to the owning
/// window through <see cref="PickImageRequested"/>.
/// </summary>
public sealed partial class WidgetIconCustomizer : UserControl
{
    private enum CustomizerTab
    {
        Preset = 0,
        Emoji = 1,
        Image = 2
    }

    private readonly Random _random = new();
    private WidgetConfig? _config;
    private List<WidgetPresetIconOption>? _categoryOptions;
    private List<WidgetPresetIconOption>? _stickerOptions;

    /// <summary>Raised after the config was mutated and persisted.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Raised when the user asked for the system image picker. The hosting
    /// flyout has already been hidden: the picker steals window focus and
    /// would light-dismiss it anyway.
    /// </summary>
    public event EventHandler? PickImageRequested;

    public FlyoutBase? HostFlyout { get; set; }

    public WidgetIconCustomizer()
    {
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            App.Log($"[WidgetIconCustomizer] InitializeComponent failed: {ex}");
            throw;
        }

        IconTabSegmented.SelectionChanged += (_, _) =>
            SelectTab((CustomizerTab)Math.Clamp(IconTabSegmented.SelectedIndex, 0, 2));
        PresetCategoriesGrid.ItemClick += PresetCategoriesGrid_ItemClick;
        PresetStickersGrid.ItemClick += PresetStickersGrid_ItemClick;
        CategoryList.SelectionChanged += CategoryList_SelectionChanged;
        EmojiGrid.ItemClick += EmojiGrid_ItemClick;
        RandomButton.Click += (_, _) => SelectRandomEmoji();
        ResetButton.Click += (_, _) => ResetToDefault();
        ChooseImageButton.Click += (_, _) =>
        {
            HostFlyout?.Hide();
            PickImageRequested?.Invoke(this, EventArgs.Empty);
        };
    }

    public void Initialize(WidgetConfig config)
    {
        _config = config;
        LocalizationService localization = App.Current.LocalizationService;
        TitleText.Text = localization.T("Widget.CustomIcon.Title");
        SubtitleText.Text = localization.T("Widget.CustomIcon.Subtitle");
        PresetTabItem.Content = localization.T("Widget.CustomIcon.TabPreset");
        EmojiTabItem.Content = localization.T("Widget.CustomIcon.TabEmoji");
        ImageTabItem.Content = localization.T("Widget.CustomIcon.TabImage");
        PresetCategoriesLabel.Text = localization.T("Widget.CustomIcon.PresetCategories");
        PresetStickersLabel.Text = localization.T("Widget.CustomIcon.PresetStickers");
        RandomButton.Content = localization.T("Widget.CustomIcon.Random");
        ResetButton.Content = localization.T("Widget.CustomIcon.Reset");
        RecentLabel.Text = localization.T("Widget.CustomIcon.Recent");
        ChooseImageButton.Content = localization.T("Widget.CustomIcon.ChooseImage");
        ImageFormatsHint.Text = localization.T("Widget.CustomIcon.ImageHint");

        PreviewDefaultIcon.IconKind = ResolveDefaultIconKind(config);

        _categoryOptions = BuildPresetCategoryOptions();
        _stickerOptions = BuildPresetStickerOptions();
        PresetCategoriesGrid.ItemsSource = _categoryOptions;
        PresetStickersGrid.ItemsSource = _stickerOptions;

        CategoryList.ItemsSource = BuildCategoryOptions();
        if (CategoryList.Items.Count > 0)
        {
            CategoryList.SelectedIndex = 0;
        }

        _ = LoadRecentAsync();
        RefreshFromConfig(initializeTabs: true);
    }

    private static string ResolveDefaultIconKind(WidgetConfig config)
    {
        string? customKind = WidgetTitleIconCustomization.GetKindOverride(config);
        if (!string.IsNullOrWhiteSpace(customKind))
        {
            return WidgetTitleIconKindNames.ToSettingValue(WidgetTitleIconKindNames.NormalizeKind(customKind));
        }

        return config.WidgetKind == WidgetKind.File
            ? WidgetTitleIconKindNames.FromFileWidget(config.FollowsDefaultStoragePath)
            : WidgetTitleIconKindNames.FromWidgetKind(config.WidgetKind);
    }

    private static List<WidgetPresetIconOption> BuildPresetCategoryOptions()
    {
        LocalizationService localization = App.Current.LocalizationService;
        WidgetTitleIconKind[] categories =
        [
            WidgetTitleIconKind.CategoryDocuments,
            WidgetTitleIconKind.CategoryImages,
            WidgetTitleIconKind.CategoryShortcuts,
            WidgetTitleIconKind.CategoryMedia,
            WidgetTitleIconKind.CategoryPackages,
            WidgetTitleIconKind.CategoryOther
        ];

        return categories
            .Select(kind =>
            {
                string label = localization.T(WidgetTitleIconKindNames.GetLocalizationKey(kind));
                string assetName = WidgetTitleIconKindNames.GetColorAssetName(kind);
                var source = new SvgImageSource(new Uri($"ms-appx:///Assets/WidgetTitleIcons/{assetName}.svg"));
                return new WidgetPresetIconOption(
                    WidgetTitleIconKindNames.ToSettingValue(kind),
                    label,
                    source);
            })
            .ToList();
    }

    private static List<WidgetPresetIconOption> BuildPresetStickerOptions()
    {
        LocalizationService localization = App.Current.LocalizationService;
        WidgetTitleIconKind[] kinds =
        [
            WidgetTitleIconKind.ManagedStorage,
            WidgetTitleIconKind.MappedFolder,
            WidgetTitleIconKind.Glance,
            WidgetTitleIconKind.Todo,
            WidgetTitleIconKind.Music,
            WidgetTitleIconKind.Weather,
            WidgetTitleIconKind.Search,
            WidgetTitleIconKind.QuickCapture,
            WidgetTitleIconKind.SystemMonitor,
            WidgetTitleIconKind.Tags
        ];

        return kinds
            .Select(kind =>
            {
                string label = localization.T(WidgetTitleIconKindNames.GetLocalizationKey(kind));
                string assetName = WidgetTitleIconKindNames.GetColorAssetName(kind);
                var source = new SvgImageSource(new Uri($"ms-appx:///Assets/WidgetTitleIcons/{assetName}.svg"));
                return new WidgetPresetIconOption(
                    WidgetTitleIconKindNames.ToSettingValue(kind),
                    label,
                    source);
            })
            .ToList();
    }

    private static List<WidgetEmojiCategoryOption> BuildCategoryOptions()
    {
        LocalizationService localization = App.Current.LocalizationService;
        return WidgetTitleIconEmojiCatalog.Categories
            .Select(category => new WidgetEmojiCategoryOption(
                category.Id,
                localization.T("Widget.CustomIcon.Category." + category.Id),
                category.Emojis))
            .ToList();
    }

    private void PresetCategoriesGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WidgetPresetIconOption option)
        {
            SelectPresetKind(option.Kind);
        }
    }

    private void PresetStickersGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is WidgetPresetIconOption option)
        {
            SelectPresetKind(option.Kind);
        }
    }

    private void CategoryList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (CategoryList.SelectedItem is WidgetEmojiCategoryOption category)
        {
            EmojiGrid.ItemsSource = category.Emojis;
        }
    }

    private void EmojiGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        EmojiGrid.SelectedItem = null;
        if (e.ClickedItem is string emoji)
        {
            SelectEmoji(emoji);
        }
    }

    private void SelectPresetKind(string kind)
    {
        if (_config is null)
        {
            return;
        }

        string? imageFileName = WidgetTitleIconCustomization.GetImageFileNameOverride(_config);
        WidgetTitleIconCustomization.SetKindOverride(_config, kind);
        WidgetTitleIconCustomization.SetEmojiOverride(_config, null);
        WidgetTitleIconCustomization.SetImageOverride(_config, null);
        if (imageFileName is not null)
        {
            WidgetTitleIconAssetStore.Current.DeleteImage(_config.Id, imageFileName);
        }

        PersistAndNotify();
        RefreshFromConfig(initializeTabs: false);
    }

    private void SelectRandomEmoji()
    {
        string[] pool = CategoryList.SelectedItem is WidgetEmojiCategoryOption category
            ? category.Emojis
            : WidgetTitleIconEmojiCatalog.GetAllEmojis();
        if (pool.Length > 0)
        {
            SelectEmoji(pool[_random.Next(pool.Length)]);
        }
    }

    private void SelectEmoji(string emoji)
    {
        if (_config is null)
        {
            return;
        }

        WidgetTitleIconCustomization.SetEmojiOverride(_config, emoji);
        PersistAndNotify();
        RefreshFromConfig(initializeTabs: false);
        _ = UpdateRecentAsync(emoji);
    }

    private void ResetToDefault()
    {
        if (_config is null)
        {
            return;
        }

        string? imageFileName = WidgetTitleIconCustomization.GetImageFileNameOverride(_config);
        WidgetTitleIconCustomization.Clear(_config);
        WidgetTitleIconCustomization.SetKindOverride(_config, null);
        if (imageFileName is not null)
        {
            WidgetTitleIconAssetStore.Current.DeleteImage(_config.Id, imageFileName);
        }

        PersistAndNotify();
        RefreshFromConfig(initializeTabs: false);
    }

    private void PersistAndNotify()
    {
        if (App.Current.SettingsService is { } settingsService)
        {
            // Per-widget chrome: the shell refresh rides the Changed event,
            // so skip the global settings notification (the dim slider fires
            // this per tick).
            settingsService.UpdateWidget(_config!, notifySubscribers: false);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void RefreshFromConfig(bool initializeTabs)
    {
        if (_config is null)
        {
            return;
        }

        string? emoji = WidgetTitleIconCustomization.GetEmojiOverride(_config);
        string? imageFileName = WidgetTitleIconCustomization.GetImageFileNameOverride(_config);
        string? imagePath = WidgetTitleIconAssetStore.Current.ResolveImagePath(
            _config.Id,
            imageFileName);

        if (initializeTabs)
        {
            if (emoji is not null)
            {
                SelectTab(CustomizerTab.Emoji);
            }
            else if (imagePath is not null)
            {
                SelectTab(CustomizerTab.Image);
            }
            else
            {
                SelectTab(CustomizerTab.Preset);
            }
        }

        bool showEmoji = emoji is not null;
        bool showImage = !showEmoji && imagePath is not null;
        PreviewEmojiText.Text = emoji ?? string.Empty;
        PreviewEmojiText.Visibility = showEmoji ? Visibility.Visible : Visibility.Collapsed;
        PreviewImage.Source = showImage
            ? WidgetTitleIconImageSourceFactory.TryCreate(imagePath)
            : null;
        PreviewImage.Visibility = showImage ? Visibility.Visible : Visibility.Collapsed;
        string resolvedKind = ResolveDefaultIconKind(_config);
        PreviewDefaultIcon.IconKind = resolvedKind;
        PreviewDefaultIcon.Visibility = showEmoji || showImage
            ? Visibility.Collapsed
            : Visibility.Visible;

        UpdatePresetSelection(resolvedKind);

        LocalizationService localization = App.Current.LocalizationService;
        ImagePanelHint.Text = localization.T(
            imagePath is null
                ? "Widget.CustomIcon.ImageNone"
                : "Widget.CustomIcon.ImageCurrent");
        ImagePreview.Source = showImage ? PreviewImage.Source : null;
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void UpdatePresetSelection(string activeKind)
    {
        string normalized = WidgetTitleIconKindNames.ToSettingValue(
            WidgetTitleIconKindNames.NormalizeKind(activeKind));

        WidgetPresetIconOption? catOption = _categoryOptions?.FirstOrDefault(o => o.Kind == normalized);
        WidgetPresetIconOption? stickerOption = _stickerOptions?.FirstOrDefault(o => o.Kind == normalized);

        if (catOption is not null)
        {
            PresetCategoriesGrid.SelectedItem = catOption;
            PresetStickersGrid.SelectedItem = null;
        }
        else if (stickerOption is not null)
        {
            PresetStickersGrid.SelectedItem = stickerOption;
            PresetCategoriesGrid.SelectedItem = null;
        }
        else
        {
            PresetCategoriesGrid.SelectedItem = null;
            PresetStickersGrid.SelectedItem = null;
        }
    }

    private void SelectTab(CustomizerTab tab)
    {
        IconTabSegmented.SelectedIndex = (int)tab;
        PresetPanel.Visibility = tab == CustomizerTab.Preset ? Visibility.Visible : Visibility.Collapsed;
        EmojiPanel.Visibility = tab == CustomizerTab.Emoji ? Visibility.Visible : Visibility.Collapsed;
        ImagePanel.Visibility = tab == CustomizerTab.Image ? Visibility.Visible : Visibility.Collapsed;
        RandomButton.Visibility = tab == CustomizerTab.Emoji ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadRecentAsync()
    {
        IReadOnlyList<string> recent = await WidgetTitleIconAssetStore.Current.LoadRecentEmojisAsync();
        DispatcherQueue.TryEnqueue(() => RebuildRecentRow(recent));
    }

    private async Task UpdateRecentAsync(string emoji)
    {
        IReadOnlyList<string> recent = await WidgetTitleIconAssetStore.Current.AddRecentEmojiAsync(emoji);
        DispatcherQueue.TryEnqueue(() => RebuildRecentRow(recent));
    }

    private void RebuildRecentRow(IReadOnlyList<string> recent)
    {
        RecentHost.Children.Clear();
        if (recent.Count == 0)
        {
            RecentPanel.Visibility = Visibility.Collapsed;
            return;
        }

        foreach (string emoji in recent)
        {
            var emojiText = new TextBlock
            {
                Text = emoji,
                FontFamily = new FontFamily("Segoe UI Emoji"),
                FontSize = 16
            };
            var button = new Button
            {
                Content = emojiText,
                MinWidth = 36,
                MinHeight = 32,
                Padding = new Thickness(4, 2, 4, 2)
            };
            string picked = emoji;
            button.Click += (_, _) => SelectEmoji(picked);
            RecentHost.Children.Add(button);
        }

        RecentPanel.Visibility = Visibility.Visible;
    }
}
