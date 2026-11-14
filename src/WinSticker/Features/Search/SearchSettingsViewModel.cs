using CommunityToolkit.Mvvm.ComponentModel;
using WinSticker.Contracts;
using WinSticker.Models;

namespace WinSticker.Features.Search;

/// <summary>Owns one visible search settings visit.</summary>
public sealed class SearchSettingsViewModel : ObservableObject, IDisposable
{
    private readonly ISearchSettings _settings;
    private readonly Func<Action, bool> _tryEnqueue;
    private readonly Action<Exception> _reportError;
    private bool _active;
    private Action? _stateChanged;
    private int _visitGeneration;
    private bool _disposed;
    private SearchSettingsSnapshot _state;
    private string? _hotkeyError;

    public SearchSettingsViewModel(ISearchSettings settings, Func<Action, bool> tryEnqueue, Action<Exception> reportError)
    {
        _settings = settings;
        _tryEnqueue = tryEnqueue;
        _reportError = reportError;
        _state = settings.Read();
    }

    public static GlobalHotkeyGesture AltSpaceGesture { get; } = new(HotkeyModifierKeys.Alt, 0x20);
    public static GlobalHotkeyGesture DefaultGesture { get; } = new(HotkeyModifierKeys.Alt, 0x44);
    public string ReservedHotkeyDisplayText => _settings.FormatHotkey(AltSpaceGesture);
    public bool IsActive => !_disposed && _active;
    public SearchSettingsSnapshot State { get => _state; private set => SetProperty(ref _state, value); }
    public string? HotkeyError { get => _hotkeyError; private set => SetProperty(ref _hotkeyError, value); }

    public void Activate()
    {
        if (_disposed || IsActive) return;
        _active = true;
        int generation = ++_visitGeneration;
        _stateChanged = () => _tryEnqueue(() =>
        {
            if (!IsActive || generation != _visitGeneration) return;
            RefreshState();
        });
        _settings.StateChanged += _stateChanged;
        HotkeyError = null;
        RefreshState();
    }

    public void Deactivate()
    {
        ++_visitGeneration;
        if (_stateChanged is not null) _settings.StateChanged -= _stateChanged;
        _stateChanged = null;
        _active = false;
    }

    public void RefreshState()
    {
        if (_disposed) return;
        State = _settings.Read();
    }

    public void UpdatePreferences(SearchPreferenceChange change)
    {
        if (!IsActive) return;
        try
        {
            _settings.UpdatePreferences(change);
            RefreshState();
        }
        catch (Exception ex) { _reportError(ex); }
    }

    public bool RequiresReservedHotkeyConfirmation(GlobalHotkeyGesture gesture) =>
        gesture == AltSpaceGesture && State.Hotkey.Gesture != gesture;

    public bool IsHotkeyOwnedByMainHotkey(GlobalHotkeyGesture gesture) =>
        IsActive && _settings.IsGestureOwnedByMainHotkey(gesture);

    public void SetHotkeyEnabled(bool enabled) => ApplyHotkeyChange(() => _settings.SetHotkeyEnabled(enabled));
    public void ApplyHotkey(GlobalHotkeyGesture gesture) => ApplyHotkeyChange(() => _settings.ApplyHotkey(gesture));
    public void ResetHotkey() => ApplyHotkey(DefaultGesture);

    private void ApplyHotkeyChange(Func<SearchHotkeyUpdateResult> action)
    {
        if (!IsActive) return;
        try
        {
            SearchHotkeyUpdateResult result = action();
            HotkeyError = result.Succeeded ? null : result.Error;
            RefreshState();
        }
        catch (Exception ex) { _reportError(ex); }
    }

    public void ReportViewError(Exception exception) => _reportError(exception);

    public void Dispose()
    {
        if (_disposed) return;
        Deactivate();
        _disposed = true;
    }
}
