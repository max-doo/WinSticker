using WinSticker.Contracts;
using WinSticker.Models;

namespace WinSticker.Services;

/// <summary>
/// Adapts Search's settings slice and borrowed runtime capabilities. Commands
/// and runtime replacement run on the host UI thread; notifications may arrive
/// on a worker thread and are marshalled by the settings editor.
/// </summary>
public sealed class SearchSettingsCoordinator : ISearchSettings, ISearchFeatureSettings, IDisposable
{
    private readonly SettingsService _settings;
    private readonly LocalizationService _localization;
    private readonly Action _ensureRuntime;
    private readonly Func<ISearchHotkeyController?> _getHotkey;
    private readonly Action<bool> _setContentSearchEnabled;
    private readonly Func<bool, bool, Task> _applyWidget;
    private readonly Action<bool> _setRuntimeEnabled;
    private readonly Func<Action, bool> _tryEnqueue;
    private readonly Action<Exception> _reportError;
    private readonly SemaphoreSlim _enableGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private bool _runtimeStopping;
    private bool _stopping;
    private bool _desiredEnabled;
    private bool _applyingWindow;
    private int _enableGeneration;
    private Task? _stopTask;
    private bool _disposed;

    public SearchSettingsCoordinator(
        SettingsService settings,
        LocalizationService localization,
        Action ensureRuntime,
        Func<ISearchHotkeyController?> getHotkey,
        Action<bool> setContentSearchEnabled,
        Func<bool, bool, Task>? applyWidget = null,
        Action<bool>? setRuntimeEnabled = null,
        Func<Action, bool>? tryEnqueue = null,
        Action<Exception>? reportError = null)
    {
        _settings = settings;
        _localization = localization;
        _ensureRuntime = ensureRuntime;
        _getHotkey = getHotkey;
        _setContentSearchEnabled = setContentSearchEnabled;
        _applyWidget = applyWidget ?? ((_, _) => _settings.SaveAsync());
        _setRuntimeEnabled = setRuntimeEnabled ?? (_ => { });
        _tryEnqueue = tryEnqueue ?? (action => { action(); return true; });
        _reportError = reportError ?? (_ => { });
        _desiredEnabled = FeatureWidgetSettings.IsEnabled(_settings.Settings, WidgetKind.Search);
        _settings.SettingsChanged += OnSettingsChanged;
    }

    public event Action? StateChanged;
    public event Action? FeatureChanged;
    public bool Enabled => FeatureWidgetSettings.IsEnabled(_settings.Settings, WidgetKind.Search);

    private bool FeatureEnabled => !_disposed && !_stopping && !_runtimeStopping &&
        FeatureWidgetSettings.IsEnabled(_settings.Settings, WidgetKind.Search);

    public SearchSettingsSnapshot Read()
    {
        SearchSettingsSlice search = _settings.Settings.Search;
        GlobalHotkeyGesture gesture = GlobalHotkeyService.NormalizeGesture(
            search.SearchHotkeyModifiers, search.SearchHotkeyKey);
        ISearchHotkeyController? hotkey = FeatureEnabled ? _getHotkey() : null;
        return new(FeatureEnabled, ReadPreferences(), new(
            hotkey is not null, search.SearchHotkeyEnabled, hotkey?.IsRegistered == true,
            gesture, GlobalHotkeyService.FormatGesture(gesture, _localization)));
    }

    private SearchPreferences ReadPreferences()
    {
        SearchSettingsSlice search = _settings.Settings.Search;
        return new(search.SearchFilesEnabled, search.SearchAdvancedSyntaxEnabled,
            search.SearchIncludeWinStickerContent, search.SearchShowRecommendations,
            search.SearchDefaultTab, search.SearchAppIconAnimation,
            search.SearchSurfaceMaterial, search.SearchSurfaceMaterialOpacity);
    }

    public async Task SetEnabledAsync(bool enabled, bool reveal = true,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_stopping || _disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        int generation = ++_enableGeneration;
        WriteEnabled(enabled);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _lifetime.Token);
        await _enableGate.WaitAsync(linked.Token);
        try
        {
            if (generation != _enableGeneration || _stopping) return;
            if (enabled) _setRuntimeEnabled(true);
            _applyingWindow = true;
            try { await _applyWidget(enabled, reveal); }
            finally { _applyingWindow = false; }
            if (generation != _enableGeneration || _stopping) return;
            if (!enabled)
            {
                _setRuntimeEnabled(false);
            }
            await _settings.SaveAsync();
        }
        finally { _enableGate.Release(); }
    }

    /// <summary>Used by direct widget creation and reset after their window work.</summary>
    public async Task CommitEnabledStateAsync(bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (_stopping || _disposed) return;
        if (_applyingWindow)
        {
            if (enabled == _desiredEnabled) WriteEnabled(enabled);
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        int generation = ++_enableGeneration;
        WriteEnabled(enabled);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken, _lifetime.Token);
        await _enableGate.WaitAsync(linked.Token);
        try
        {
            if (generation != _enableGeneration || _stopping) return;
            if (enabled) _setRuntimeEnabled(true);
            else
            {
                _setRuntimeEnabled(false);
            }
            await _settings.SaveAsync();
        }
        finally { _enableGate.Release(); }
    }

    private void WriteEnabled(bool enabled)
    {
        bool changed = Enabled != enabled || _desiredEnabled != enabled;
        FeatureWidgetSettings.SetEnabled(_settings.Settings, WidgetKind.Search, enabled);
        _desiredEnabled = enabled;
        _runtimeStopping = !enabled;
        if (changed)
        {
            _settings.SaveDebounced();
            FeatureChanged?.Invoke();
        }
        StateChanged?.Invoke();
    }

    public string FormatHotkey(GlobalHotkeyGesture gesture) =>
        GlobalHotkeyService.FormatGesture(gesture, _localization);

    public void UpdatePreferences(SearchPreferenceChange change)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        SearchPreferences before = ReadPreferences();
        SearchSettingsSlice search = _settings.Settings.Search;
        if (change.FilesEnabled is { } filesEnabled) search.SearchFilesEnabled = filesEnabled;
        if (change.AdvancedSyntax is { } syntax) search.SearchAdvancedSyntaxEnabled = syntax;
        if (change.IncludeWinStickerContent is { } content) search.SearchIncludeWinStickerContent = content;
        if (change.ShowRecommendations is { } recommendations) search.SearchShowRecommendations = recommendations;
        if (change.DefaultTab is { } tab)
        {
            tab = tab.Trim().ToLowerInvariant();
            search.SearchDefaultTab = tab is "all" or "app" or "file" or "winsticker" ? tab : "all";
        }
        if (change.IconAnimation is { } animation) search.SearchAppIconAnimation = Math.Clamp(animation, 0, 3);
        if (change.SurfaceMaterial is { } material) search.SearchSurfaceMaterial = material;
        if (change.SurfaceMaterialOpacity is { } opacity) search.SearchSurfaceMaterialOpacity = Math.Clamp(opacity, 0.05, 1.0);
        SearchPreferences after = ReadPreferences();
        if (before == after) return;
        _settings.SaveDebounced();
        if (before.SurfaceMaterial != after.SurfaceMaterial ||
            Math.Abs(before.SurfaceMaterialOpacity - after.SurfaceMaterialOpacity) > 0.001)
        {
            _settings.NotifyAppearancePreviewNow();
        }
        if (before.IncludeWinStickerContent != after.IncludeWinStickerContent)
            _setContentSearchEnabled(after.IncludeWinStickerContent);
    }

    public SearchHotkeyUpdateResult SetHotkeyEnabled(bool enabled)
    {
        ISearchHotkeyController? hotkey = GetHotkeyForUserAction();
        if (hotkey is null) return UnavailableHotkey();
        hotkey.SetEnabled(enabled);
        StateChanged?.Invoke();
        return enabled && !hotkey.IsRegistered ? FailedHotkey() : new(true);
    }

    public SearchHotkeyUpdateResult ApplyHotkey(GlobalHotkeyGesture gesture)
    {
        ISearchHotkeyController? hotkey = GetHotkeyForUserAction();
        if (hotkey is null) return UnavailableHotkey();
        bool applied = hotkey.TryApplyGesture(gesture, out string? error);
        StateChanged?.Invoke();
        return applied ? new(true) : FailedHotkey(error);
    }

    public bool IsGestureOwnedByMainHotkey(GlobalHotkeyGesture gesture) =>
        _getHotkey()?.IsGestureOwnedByMainHotkey(gesture) == true;

    private SearchHotkeyUpdateResult UnavailableHotkey() =>
        new(false, _localization.T("Settings.Search.Hotkey.Status.Disabled"));

    private SearchHotkeyUpdateResult FailedHotkey(string? error = null) =>
        new(false, error ?? _localization.T("Settings.Search.Hotkey.Status.Failed"));

    private ISearchHotkeyController? GetHotkeyForUserAction()
    {
        if (!FeatureEnabled) return null;
        if (_getHotkey() is null) _ensureRuntime();
        return _getHotkey();
    }

    internal void OnRuntimeStopping()
    {
        _runtimeStopping = true;
        StateChanged?.Invoke();
    }

    internal void OnRuntimeChanged()
    {
        _runtimeStopping = false;
        StateChanged?.Invoke();
    }

    private void OnSettingsChanged()
    {
        if (_disposed || _stopping) return;
        _tryEnqueue(() =>
        {
            if (_disposed || _stopping) return;
            bool enabled = Enabled;
            if (enabled == _desiredEnabled)
            {
                StateChanged?.Invoke();
                return;
            }
            _ = ApplyExternalChangeAsync(enabled);
        });
    }

    private async Task ApplyExternalChangeAsync(bool enabled)
    {
        try { await SetEnabledAsync(enabled, reveal: enabled); }
        catch (OperationCanceledException) when (_stopping) { }
        catch (Exception ex) { _reportError(ex); }
    }

    public Task StopAsync() => _stopTask ??= StopCoreAsync();

    private async Task StopCoreAsync()
    {
        _stopping = true;
        ++_enableGeneration;
        _settings.SettingsChanged -= OnSettingsChanged;
        _lifetime.Cancel();
        await _enableGate.WaitAsync();
        try { Dispose(); }
        finally
        {
            _enableGate.Release();
            _enableGate.Dispose();
            _lifetime.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _stopping = true;
        _settings.SettingsChanged -= OnSettingsChanged;
        _lifetime.Cancel();
    }
}
