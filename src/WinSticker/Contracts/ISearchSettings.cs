using WinSticker.Models;

namespace WinSticker.Contracts;

public sealed record SearchPreferences(
    bool FilesEnabled,
    bool AdvancedSyntax,
    bool IncludeWinStickerContent,
    bool ShowRecommendations,
    string DefaultTab,
    int IconAnimation,
    SearchSurfaceMaterialMode SurfaceMaterial = SearchSurfaceMaterialMode.FollowSystem,
    double SurfaceMaterialOpacity = 0.6);

public sealed record SearchPreferenceChange(
    bool? FilesEnabled = null,
    bool? AdvancedSyntax = null,
    bool? IncludeWinStickerContent = null,
    bool? ShowRecommendations = null,
    string? DefaultTab = null,
    int? IconAnimation = null,
    SearchSurfaceMaterialMode? SurfaceMaterial = null,
    double? SurfaceMaterialOpacity = null);

public sealed record SearchHotkeyState(
    bool Available,
    bool Enabled,
    bool Registered,
    GlobalHotkeyGesture Gesture,
    string DisplayText);

public sealed record SearchSettingsSnapshot(
    bool FeatureEnabled,
    SearchPreferences Preferences,
    SearchHotkeyState Hotkey);

public readonly record struct SearchHotkeyUpdateResult(bool Succeeded, string? Error = null);

/// <summary>Settings operations; the caller owns its requests, never the shared search runtime.</summary>
public interface ISearchSettings
{
    SearchSettingsSnapshot Read();
    string FormatHotkey(GlobalHotkeyGesture gesture);
    event Action? StateChanged;
    void UpdatePreferences(SearchPreferenceChange change);
    SearchHotkeyUpdateResult SetHotkeyEnabled(bool enabled);
    SearchHotkeyUpdateResult ApplyHotkey(GlobalHotkeyGesture gesture);
    bool IsGestureOwnedByMainHotkey(GlobalHotkeyGesture gesture);
}

/// <summary>One writer for the Search master switch and its global runtime transition.</summary>
public interface ISearchFeatureSettings
{
    bool Enabled { get; }
    event Action? FeatureChanged;
    Task SetEnabledAsync(bool enabled, bool reveal = true, CancellationToken cancellationToken = default);
    Task CommitEnabledStateAsync(bool enabled, CancellationToken cancellationToken = default);
    Task StopAsync();
}

public interface ISearchHotkeyController
{
    bool IsRegistered { get; }
    GlobalHotkeyGesture CurrentGesture { get; }
    void SetEnabled(bool enabled);
    bool TryApplyGesture(GlobalHotkeyGesture gesture, out string? error);
    bool IsGestureOwnedByMainHotkey(GlobalHotkeyGesture gesture);
}
