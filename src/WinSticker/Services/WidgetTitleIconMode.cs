namespace WinSticker.Services;

using WinSticker.Models;

public enum WidgetTitleIconMode
{
    FilledMono,
    LineMono,
    Color,
    Hidden,
    TextLabel
}

public static class WidgetTitleIconModeNames
{
    public const string FilledMono = Contracts.WidgetTitleIconKinds.FilledMono;
    public const string LineMono = Contracts.WidgetTitleIconKinds.LineMono;
    public const string Color = Contracts.WidgetTitleIconKinds.Color;
    public const string Hidden = Contracts.WidgetTitleIconKinds.Hidden;
    public const string TextLabel = Contracts.WidgetTitleIconKinds.TextLabel;

    public static WidgetTitleIconMode NormalizeMode(string? value)
    {
        return Enum.TryParse(value, ignoreCase: true, out WidgetTitleIconMode mode)
            ? mode
            : WidgetTitleIconMode.Color;
    }

    public static string NormalizeSettingValue(string? value)
    {
        return ToSettingValue(NormalizeMode(value));
    }

    public static string ToSettingValue(WidgetTitleIconMode mode)
    {
        return mode switch
        {
            WidgetTitleIconMode.FilledMono => FilledMono,
            WidgetTitleIconMode.LineMono => LineMono,
            WidgetTitleIconMode.Color => Color,
            WidgetTitleIconMode.Hidden => Hidden,
            WidgetTitleIconMode.TextLabel => TextLabel,
            _ => Color
        };
    }
}

public enum WidgetTitleIconKind
{
    Default,
    ManagedStorage,
    MappedFolder,
    QuickCapture,
    Todo,
    Music,
    Weather,
    Glance,
    Tags,
    Search,
    SystemMonitor,
    CategoryDocuments,
    CategoryImages,
    CategoryShortcuts,
    CategoryMedia,
    CategoryPackages,
    CategoryOther
}

public static class WidgetTitleIconKindNames
{
    public const string Default = nameof(WidgetTitleIconKind.Default);
    public const string ManagedStorage = nameof(WidgetTitleIconKind.ManagedStorage);
    public const string MappedFolder = nameof(WidgetTitleIconKind.MappedFolder);
    public const string QuickCapture = nameof(WidgetTitleIconKind.QuickCapture);
    public const string Todo = nameof(WidgetTitleIconKind.Todo);
    public const string Music = nameof(WidgetTitleIconKind.Music);
    public const string Weather = nameof(WidgetTitleIconKind.Weather);
    public const string Glance = nameof(WidgetTitleIconKind.Glance);
    public const string Tags = nameof(WidgetTitleIconKind.Tags);
    public const string Search = nameof(WidgetTitleIconKind.Search);
    public const string SystemMonitor = nameof(WidgetTitleIconKind.SystemMonitor);
    public const string CategoryDocuments = nameof(WidgetTitleIconKind.CategoryDocuments);
    public const string CategoryImages = nameof(WidgetTitleIconKind.CategoryImages);
    public const string CategoryShortcuts = nameof(WidgetTitleIconKind.CategoryShortcuts);
    public const string CategoryMedia = nameof(WidgetTitleIconKind.CategoryMedia);
    public const string CategoryPackages = nameof(WidgetTitleIconKind.CategoryPackages);
    public const string CategoryOther = nameof(WidgetTitleIconKind.CategoryOther);

    public static WidgetTitleIconKind NormalizeKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return WidgetTitleIconKind.Default;
        }

        if (Enum.TryParse(value, ignoreCase: true, out WidgetTitleIconKind kind))
        {
            return kind;
        }

        return FromCategoryId(value);
    }

    public static WidgetTitleIconKind FromCategoryId(string? categoryId) =>
        categoryId switch
        {
            DesktopOrganizationCategoryIds.Documents => WidgetTitleIconKind.CategoryDocuments,
            DesktopOrganizationCategoryIds.Images => WidgetTitleIconKind.CategoryImages,
            DesktopOrganizationCategoryIds.Shortcuts => WidgetTitleIconKind.CategoryShortcuts,
            DesktopOrganizationCategoryIds.Media => WidgetTitleIconKind.CategoryMedia,
            DesktopOrganizationCategoryIds.Packages => WidgetTitleIconKind.CategoryPackages,
            DesktopOrganizationCategoryIds.Other => WidgetTitleIconKind.CategoryOther,
            _ => WidgetTitleIconKind.Default
        };

    public static string ToSettingValue(WidgetTitleIconKind kind)
    {
        return kind switch
        {
            WidgetTitleIconKind.ManagedStorage => ManagedStorage,
            WidgetTitleIconKind.MappedFolder => MappedFolder,
            WidgetTitleIconKind.QuickCapture => QuickCapture,
            WidgetTitleIconKind.Todo => Todo,
            WidgetTitleIconKind.Music => Music,
            WidgetTitleIconKind.Weather => Weather,
            WidgetTitleIconKind.Glance => Glance,
            WidgetTitleIconKind.Tags => Tags,
            WidgetTitleIconKind.Search => Search,
            WidgetTitleIconKind.SystemMonitor => SystemMonitor,
            WidgetTitleIconKind.CategoryDocuments => CategoryDocuments,
            WidgetTitleIconKind.CategoryImages => CategoryImages,
            WidgetTitleIconKind.CategoryShortcuts => CategoryShortcuts,
            WidgetTitleIconKind.CategoryMedia => CategoryMedia,
            WidgetTitleIconKind.CategoryPackages => CategoryPackages,
            WidgetTitleIconKind.CategoryOther => CategoryOther,
            _ => Default
        };
    }

    public static string FromFileWidget(bool followsDefaultStoragePath)
    {
        return followsDefaultStoragePath ? ManagedStorage : MappedFolder;
    }

    public static string FromWidgetKind(WidgetKind kind)
    {
        return kind switch
        {
            WidgetKind.File => ManagedStorage,
            WidgetKind.QuickCapture => QuickCapture,
            WidgetKind.Todo => Todo,
            WidgetKind.Music => Music,
            WidgetKind.Weather => Weather,
            WidgetKind.Glance => Glance,
            WidgetKind.Tags => Tags,
            WidgetKind.Search => Search,
            WidgetKind.SystemMonitor => SystemMonitor,
            _ => Default
        };
    }

    public static string FromLegacyGlyph(string? glyph)
    {
        return glyph switch
        {
            "\uE8B7" => ManagedStorage,
            "\uE71B" => MappedFolder,
            "\uE70F" => QuickCapture,
            "\uE9D5" => Todo,
            "\uEC4F" => Music,
            "\uE706" => Weather,
            "\uE8EC" => Tags,
            "\uE721" => Search,
            "\uE9D9" => SystemMonitor,
            _ => Default
        };
    }

    public static string GetLocalizationKey(WidgetTitleIconKind kind)
    {
        return kind switch
        {
            WidgetTitleIconKind.ManagedStorage => "WidgetTitleIcon.Label.ManagedStorage",
            WidgetTitleIconKind.MappedFolder => "WidgetTitleIcon.Label.MappedFolder",
            WidgetTitleIconKind.QuickCapture => "WidgetTitleIcon.Label.QuickCapture",
            WidgetTitleIconKind.Todo => "WidgetTitleIcon.Label.Todo",
            WidgetTitleIconKind.Music => "WidgetTitleIcon.Label.Music",
            WidgetTitleIconKind.Weather => "WidgetTitleIcon.Label.Weather",
            WidgetTitleIconKind.Glance => "Glance.Title",
            WidgetTitleIconKind.Tags => "WidgetTitleIcon.Label.Tags",
            WidgetTitleIconKind.Search => "WidgetTitleIcon.Label.Search",
            WidgetTitleIconKind.SystemMonitor => "WidgetTitleIcon.Label.SystemMonitor",
            WidgetTitleIconKind.CategoryDocuments => "DesktopOrganization.Category.Documents",
            WidgetTitleIconKind.CategoryImages => "DesktopOrganization.Category.Images",
            WidgetTitleIconKind.CategoryShortcuts => "DesktopOrganization.Category.Shortcuts",
            WidgetTitleIconKind.CategoryMedia => "DesktopOrganization.Category.Media",
            WidgetTitleIconKind.CategoryPackages => "DesktopOrganization.Category.Packages",
            WidgetTitleIconKind.CategoryOther => "DesktopOrganization.Category.Other",
            _ => "WidgetTitleIcon.Label.Default"
        };
    }

    public static string GetColorAssetName(WidgetTitleIconKind kind)
    {
        return kind switch
        {
            WidgetTitleIconKind.ManagedStorage => "managed-storage",
            WidgetTitleIconKind.MappedFolder => "mapped-folder",
            WidgetTitleIconKind.QuickCapture => "quick-capture",
            WidgetTitleIconKind.Todo => "todo",
            WidgetTitleIconKind.Music => "music",
            WidgetTitleIconKind.Weather => "weather",
            WidgetTitleIconKind.Glance => "glance",
            WidgetTitleIconKind.Tags => "tags",
            WidgetTitleIconKind.Search => "search",
            WidgetTitleIconKind.SystemMonitor => "system-monitor",
            WidgetTitleIconKind.CategoryDocuments => "category-documents",
            WidgetTitleIconKind.CategoryImages => "category-images",
            WidgetTitleIconKind.CategoryShortcuts => "category-shortcuts",
            WidgetTitleIconKind.CategoryMedia => "category-media",
            WidgetTitleIconKind.CategoryPackages => "category-packages",
            WidgetTitleIconKind.CategoryOther => "category-other",
            _ => "default"
        };
    }
}
