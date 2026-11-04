using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using WinSticker.Models;
using WinSticker.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;

namespace WinSticker.ViewModels;

public sealed partial class QuickCaptureWidgetViewModel
{
    private void OnQuickCaptureChangeDetailed(QuickCaptureChange change)
    {
        if (_isDisposed)
        {
            return;
        }

        if (!_isWindowRefreshEnabled)
        {
            Interlocked.Exchange(ref _windowRefreshDirty, 1);
            return;
        }

        if (!_dispatcherQueue.HasThreadAccess)
        {
            _dispatcherQueue.TryEnqueue(() => OnQuickCaptureChangeDetailed(change));
            return;
        }

        if (change.Kind == QuickCaptureChangeKind.NoteSaved && change.NoteIds.Count > 0)
        {
            // One note's own file was saved: update that row in place; a
            // full GetDataAsync round trip per keystroke save is exactly
            // what independent note files exist to remove.
            UpdateNoteRowsAsync(change.NoteIds).LogQuickCaptureFailure();
            return;
        }

        RefreshVisibleItemsImmediately();
    }

    private async Task UpdateNoteRowsAsync(IReadOnlyList<string> noteIds)
    {
        foreach (string id in noteIds)
        {
            if (!_itemViewModelCache.TryGetValue(id, out QuickCaptureItemViewModel? row))
            {
                RefreshVisibleItemsImmediately();
                return;
            }

            QuickCaptureItem? model = await _quickCaptureService.GetNoteAsync(id);
            if (model is null)
            {
                RefreshVisibleItemsImmediately();
                return;
            }

            row.Update(model);
            row.UpdateSearchText(SearchText);
            if (_cachedData is { } data)
            {
                int index = data.Items.FindIndex(item => item.Id == id);
                if (index >= 0) data.Items[index] = model;
            }
        }

        if (_cachedData is { } cachedData) await RefreshFromDataAsync(cachedData);
    }

    private void OnLanguageChanged()
    {
        if (_isDisposed)
        {
            return;
        }

        UpdateEmptyStateText();
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(RecordsTabText));
        OnPropertyChanged(nameof(PinnedTabText));
        OnPropertyChanged(nameof(RecentTabText));
        OnPropertyChanged(nameof(EnableRecentCaptureText));
        OnPropertyChanged(nameof(SearchPlaceholderText));
        OnPropertyChanged(nameof(CloseSearchText));
        OnPropertyChanged(nameof(SearchCancelText));
        OnPropertyChanged(nameof(InputPlaceholderText));
        OnPropertyChanged(nameof(AddNoteText));
        OnPropertyChanged(nameof(ExpandInputTooltipText));
        OnPropertyChanged(nameof(DetailBackText));
        OnPropertyChanged(nameof(AddFileText));
        OnPropertyChanged(nameof(DetailRemoveAttachmentText));
        OnPropertyChanged(nameof(DetailTitlePlaceholderText));
        OnPropertyChanged(nameof(DetailBodyPlaceholderText));
        OnPropertyChanged(nameof(DetailAppearanceText));
        OnPropertyChanged(nameof(DetailCopyText));
        OnPropertyChanged(nameof(DetailPinText));
        OnPropertyChanged(nameof(DetailCopyImageText));
        OnPropertyChanged(nameof(DetailReplaceImageText));
        OnPropertyChanged(nameof(DetailDeleteText));
        OnPropertyChanged(nameof(DetailEditText));
        OnPropertyChanged(nameof(DetailDoneText));
        OnPropertyChanged(nameof(DetailReadOnlyText));
        OnPropertyChanged(nameof(DetailNoSelectionText));
        OnPropertyChanged(nameof(DetailSplitterText));
        OnPropertyChanged(nameof(MaterialDefaultText));
        OnPropertyChanged(nameof(MaterialPaperText));
        OnPropertyChanged(nameof(MaterialYellowText));
        OnPropertyChanged(nameof(MaterialRoseText));
        OnPropertyChanged(nameof(MaterialMintText));
        OnPropertyChanged(nameof(MaterialBlueText));
        OnPropertyChanged(nameof(SearchScopeText));
        OnPropertyChanged(nameof(SearchScopeVisibility));
        OnPropertyChanged(nameof(RecentCaptureStatusText));
        OnPropertyChanged(nameof(RecentCaptureStatusVisibility));
        OnPropertyChanged(nameof(RecentCaptureActionVisibility));
        foreach (var item in Items)
        {
            item.Update(item.ToModel());
            item.UpdateSearchText(SearchText);
        }
    }

    private void OnSettingsChanged()
    {
        if (_isDisposed)
        {
            return;
        }

        if (!_dispatcherQueue.HasThreadAccess)
        {
            _dispatcherQueue.TryEnqueue(OnSettingsChanged);
            return;
        }

        UpdateEmptyStateText();
        RefreshAppearanceFromSettings();
        ApplyTabVisibilityFromSettings();
        OnPropertyChanged(nameof(ItemPreviewLineCount));
        OnPropertyChanged(nameof(EditorEnterBehavior));
        OnPropertyChanged(nameof(EditorContentFormat));
        OnPropertyChanged(nameof(CreatedTimeVisibility));
        OnPropertyChanged(nameof(RecentCaptureStatusText));
        OnPropertyChanged(nameof(RecentCaptureStatusVisibility));
        OnPropertyChanged(nameof(RecentCaptureActionVisibility));
    }

    private void RefreshAppearanceFromSettings()
    {
        var settings = _settingsService.Settings;
        WidgetOpacity = settings.WidgetOpacity;
        TabStyle = settings.QuickCaptureTabStyle;
        TextSize = SettingsService.NormalizeTextSize(
            (settings.QuickCaptureListTextSize > 0 ? settings.QuickCaptureListTextSize : settings.TextSize));
        ContentTextSize = SettingsService.NormalizeTextSize(
            (settings.QuickCaptureContentTextSize > 0 ? settings.QuickCaptureContentTextSize : settings.TextSize));
        IconSize = SettingsService.NormalizeIconSize(settings.IconSize);
        LayoutDensityScale = NormalizeDensity(settings.LayoutDensityScale);
        OnPropertyChanged(nameof(TitleIconSize));
        OnPropertyChanged(nameof(ActionIconSize));
        OnPropertyChanged(nameof(EmptyIconSize));

        foreach (var item in Items)
        {
            item.UpdateAppearance(TextSize, IconSize, ContentTextSize);
            item.UpdateSearchText(SearchText);
        }
    }

    private void ApplyTabVisibilityFromSettings()
    {
        var settings = _settingsService.Settings;
        _showTabBar = settings.QuickCaptureShowTabBar;
        _showRecordsTab = settings.QuickCaptureShowRecordsTab;
        _showPinnedTab = settings.QuickCaptureShowPinnedTab;
        _showRecentTab = settings.QuickCaptureShowRecentTab;
        OnPropertyChanged(nameof(TabBarVisibility));
        OnPropertyChanged(nameof(RecordsTabVisibility));
        OnPropertyChanged(nameof(PinnedTabVisibility));
        OnPropertyChanged(nameof(RecentTabVisibility));
        OnPropertyChanged(nameof(VisibleTabCount));

        if (!IsViewVisible(SelectedView))
        {
            SelectedView = MapDefaultView(SettingsService.GetFirstVisibleQuickCaptureTab(settings));
        }
    }

    private bool IsViewVisible(QuickCaptureViewMode view) => view switch
    {
        QuickCaptureViewMode.Pinned => _showPinnedTab,
        QuickCaptureViewMode.Recent => _showRecentTab,
        _ => _showRecordsTab
    };

    private static double NormalizeDensity(double value) =>
        double.IsFinite(value)
            ? Math.Clamp(value, SettingsService.MinLayoutDensityScale, SettingsService.MaxLayoutDensityScale)
            : SettingsService.DefaultLayoutDensityScale;

    private double DensityMetric(double compact, double standard, double relaxed)
    {
        const double standardPoint = SettingsService.DefaultLayoutDensityScale;
        double value = LayoutDensityScale <= standardPoint
            ? Lerp(compact, standard, LayoutDensityScale / standardPoint)
            : Lerp(standard, relaxed, (LayoutDensityScale - standardPoint) / (1 - standardPoint));
        return Math.Round(value, 2);
    }

    private static double Lerp(double min, double max, double t) =>
        min + ((max - min) * Math.Clamp(t, 0, 1));

    private async Task RefreshVisibleItemsAsync()
    {
        if (_isDisposed)
        {
            return;
        }

        int generation = System.Threading.Interlocked.Increment(ref _visibleItemsRefreshGeneration);
        var data = await _quickCaptureService.GetDataAsync();
        if (_isDisposed || generation != System.Threading.Volatile.Read(ref _visibleItemsRefreshGeneration))
        {
            return;
        }

        _cachedData = data;
        await RefreshFromDataAsync(data);
    }

    private void ScheduleVisibleItemsRefresh()
    {
        if (_isDisposed)
        {
            return;
        }

        if (!_dispatcherQueue.HasThreadAccess)
        {
            _dispatcherQueue.TryEnqueue(ScheduleVisibleItemsRefresh);
            return;
        }

        _searchRefreshTimer.Stop();
        _searchRefreshTimer.Start();
    }

    private void RefreshVisibleItemsImmediately()
    {
        if (_isDisposed)
        {
            return;
        }

        if (!_dispatcherQueue.HasThreadAccess)
        {
            _dispatcherQueue.TryEnqueue(RefreshVisibleItemsImmediately);
            return;
        }

        _searchRefreshTimer.Stop();
        RefreshVisibleItemsAsync().LogQuickCaptureFailure();
    }

    private void SearchRefreshTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (_isDisposed)
        {
            return;
        }

        sender.Stop();
        RefreshVisibleItemsAsync().LogQuickCaptureFailure();
    }
}
