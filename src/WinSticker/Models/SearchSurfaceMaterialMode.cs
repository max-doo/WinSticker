namespace WinSticker.Models;

/// <summary>
/// How the search sticker window's surface material relates to the global appearance setting.
/// </summary>
public enum SearchSurfaceMaterialMode
{
    /// <summary>Use the global widget material and opacity.</summary>
    FollowSystem,

    /// <summary>No window backdrop and no window border — search capsule floats on the desktop.</summary>
    Transparent,

    /// <summary>Acrylic frosted glass with custom opacity.</summary>
    Glass
}
