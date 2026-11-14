using WinSticker.Contracts;
using WinSticker.Features.Search;
using WinSticker.Models;
using WinSticker.Services;

namespace WinSticker.Tests;

public sealed class SearchSettingsCoordinatorTests : IAsyncLifetime
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "WinSticker.Tests", Guid.NewGuid().ToString("N"));
    private readonly SettingsService _settings;
    private readonly List<SearchSettingsCoordinator> _coordinators = [];

    public SearchSettingsCoordinatorTests() => _settings = new SettingsService(_root);
    public Task InitializeAsync() => Task.CompletedTask;

    [Fact]
    public async Task RapidEnableDisableDoesNotLetOldWindowReenableSearch()
    {
        var pendingWindow = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<string>();
        SearchSettingsCoordinator? coordinator = null;
        coordinator = Create(
            applyWidget: async (enabled, _) =>
            {
                order.Add($"window:{enabled}");
                if (enabled) await pendingWindow.Task;
                await coordinator!.CommitEnabledStateAsync(enabled);
            },
            setRuntime: enabled => order.Add($"runtime:{enabled}"));
        Task first = coordinator.SetEnabledAsync(true);
        Task last = coordinator.SetEnabledAsync(false);
        Assert.False(coordinator.Enabled);
        pendingWindow.SetResult();
        await Task.WhenAll(first, last);
        Assert.False(coordinator.Enabled);
        Assert.Equal("runtime:False", order.Last());
        Assert.Equal(1, order.Count(item => item == "runtime:True"));
    }

    [Fact]
    public async Task ExternalSettingChangeReconcilesWindowAndFailureCanRetry()
    {
        int runtimeStarts = 0;
        var disabledApplied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var coordinator = Create(
            applyWidget: (enabled, _) =>
            {
                if (!enabled) disabledApplied.TrySetResult();
                return Task.CompletedTask;
            },
            setRuntime: enabled =>
            {
                if (enabled && ++runtimeStarts == 1) throw new IOException("runtime unavailable");
            });
        await Assert.ThrowsAsync<IOException>(() => coordinator.SetEnabledAsync(true));
        Assert.True(coordinator.Enabled);
        await coordinator.SetEnabledAsync(true);
        Assert.Equal(2, runtimeStarts);

        FeatureWidgetSettings.SetEnabled(_settings.Settings, WidgetKind.Search, false);
        await _settings.SaveAsync();
        await disabledApplied.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(coordinator.Enabled);
    }

    [Fact]
    public async Task Preferences_OnlyUpdateSearchSliceAndApplyLiveContentScopeOnce()
    {
        _settings.Settings.Language = "zh-TW";
        _settings.Settings.Todo.TodoDefaultReminderOffsetMinutes = 30;
        var scopes = new List<bool>();
        var coordinator = Create(scopes: scopes.Add);
        coordinator.UpdatePreferences(new(IncludeWinStickerContent: false, DefaultTab: "APP", IconAnimation: 2));
        coordinator.UpdatePreferences(new(IncludeWinStickerContent: false));
        Assert.Equal(new[] { false }, scopes);
        Assert.Equal("app", coordinator.Read().Preferences.DefaultTab);
        Assert.Equal("zh-TW", _settings.Settings.Language);
        Assert.Equal(30, _settings.Settings.Todo.TodoDefaultReminderOffsetMinutes);
        await _settings.FlushPendingSaveAsync();
        var reloaded = new SettingsService(_root);
        await reloaded.LoadAsync();
        Assert.False(reloaded.Settings.Search.SearchIncludeWinStickerContent);
        Assert.Equal(2, reloaded.Settings.Search.SearchAppIconAnimation);
    }

    [Fact]
    public void HotkeyFailure_IsReportedWithoutOverwritingThePreviousGesture()
    {
        FeatureWidgetSettings.SetEnabled(_settings.Settings, WidgetKind.Search, true);
        var hotkey = new FakeHotkey(_settings) { RejectGesture = true };
        var coordinator = Create(() => hotkey);
        GlobalHotkeyGesture before = coordinator.Read().Hotkey.Gesture;
        SearchHotkeyUpdateResult result = coordinator.ApplyHotkey(SearchSettingsViewModel.AltSpaceGesture);
        Assert.False(result.Succeeded);
        Assert.Equal("already-owned", result.Error);
        Assert.Equal(before, coordinator.Read().Hotkey.Gesture);

        SearchHotkeyUpdateResult enabled = coordinator.SetHotkeyEnabled(true);
        Assert.False(enabled.Succeeded);
        Assert.NotNull(enabled.Error);
        Assert.True(coordinator.Read().Hotkey.Enabled);
        Assert.False(coordinator.Read().Hotkey.Registered);
    }

    private SearchSettingsCoordinator Create(
        Func<ISearchHotkeyController?>? hotkey = null, Action<bool>? scopes = null,
        Func<bool, bool, Task>? applyWidget = null, Action<bool>? setRuntime = null)
    {
        var coordinator = new SearchSettingsCoordinator(_settings, TestServices.CreateLocalizationService(),
            () => { }, hotkey ?? (() => null), scopes ?? (_ => { }),
            applyWidget, setRuntime);
        _coordinators.Add(coordinator);
        return coordinator;
    }

    public async Task DisposeAsync()
    {
        foreach (var coordinator in _coordinators) coordinator.Dispose();
        await _settings.FlushPendingSaveAsync();
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private sealed class FakeHotkey(SettingsService settings) : ISearchHotkeyController
    {
        public bool RejectGesture { get; init; }
        public bool IsRegistered => false;
        public GlobalHotkeyGesture CurrentGesture => new(
            (HotkeyModifierKeys)settings.Settings.Search.SearchHotkeyModifiers, settings.Settings.Search.SearchHotkeyKey);
        public void SetEnabled(bool enabled) => settings.Settings.Search.SearchHotkeyEnabled = enabled;
        public bool IsGestureOwnedByMainHotkey(GlobalHotkeyGesture gesture) => false;
        public bool TryApplyGesture(GlobalHotkeyGesture gesture, out string? error)
        {
            error = RejectGesture ? "already-owned" : null;
            if (RejectGesture) return false;
            settings.Settings.Search.SearchHotkeyModifiers = (int)gesture.Modifiers;
            settings.Settings.Search.SearchHotkeyKey = gesture.VirtualKey;
            return true;
        }
    }
}
