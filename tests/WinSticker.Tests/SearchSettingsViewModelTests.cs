using WinSticker.Contracts;
using WinSticker.Features.Search;
using WinSticker.Models;

namespace WinSticker.Tests;

public sealed class SearchSettingsViewModelTests
{
    [Fact]
    public void ReservedGestureRequiresConfirmation_AndConflictKeepsCurrentGesture()
    {
        var settings = new FakeSettings { HotkeyResult = new(false, "conflict") };
        using var editor = CreateEditor(settings);
        editor.Activate();
        GlobalHotkeyGesture previous = editor.State.Hotkey.Gesture;
        Assert.True(editor.RequiresReservedHotkeyConfirmation(SearchSettingsViewModel.AltSpaceGesture));
        Assert.False(editor.RequiresReservedHotkeyConfirmation(previous));
        editor.ApplyHotkey(SearchSettingsViewModel.AltSpaceGesture);
        Assert.Equal("conflict", editor.HotkeyError);
        Assert.Equal(previous, editor.State.Hotkey.Gesture);
        editor.ResetHotkey();
        Assert.Equal(SearchSettingsViewModel.DefaultGesture, settings.LastGesture);
    }

    private static SearchSettingsViewModel CreateEditor(FakeSettings settings) =>
        new(settings, action => { action(); return true; }, exception => throw new InvalidOperationException("Unexpected error", exception));

    private sealed class FakeSettings : ISearchSettings, IDisposable
    {
        private Action? _changed;
        public int Subscribers { get; private set; }
        public int Writes { get; private set; }
        public int Disposals { get; private set; }
        public GlobalHotkeyGesture LastGesture { get; private set; }
        public SearchHotkeyUpdateResult HotkeyResult { get; init; } = new(true);
        public SearchSettingsSnapshot Snapshot { get; set; } = new(true,
            new(true, false, true, true, "all", 0),
            new(true, true, true, SearchSettingsViewModel.DefaultGesture, "Alt + D"));
        public event Action? StateChanged
        {
            add { _changed += value; Subscribers++; }
            remove { _changed -= value; Subscribers--; }
        }
        public Action? CaptureNotification() => _changed;
        public SearchSettingsSnapshot Read() => Snapshot;
        public string FormatHotkey(GlobalHotkeyGesture gesture) => "Alt + Space";
        public void UpdatePreferences(SearchPreferenceChange change) => Writes++;
        public SearchHotkeyUpdateResult SetHotkeyEnabled(bool enabled) { Writes++; return HotkeyResult; }
        public SearchHotkeyUpdateResult ApplyHotkey(GlobalHotkeyGesture gesture) { Writes++; LastGesture = gesture; return HotkeyResult; }
        public bool IsGestureOwnedByMainHotkey(GlobalHotkeyGesture gesture) => false;
        public void Dispose() => Disposals++;
    }
}
