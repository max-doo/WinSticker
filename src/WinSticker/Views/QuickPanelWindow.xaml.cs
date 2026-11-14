using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using CommunityToolkit.WinUI.Controls;
using WinSticker.Helpers;
using WinSticker.Models;
using WinSticker.Platform;
using WinSticker.Services;
using WinSticker.ViewModels;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;
using WinRT;
using WinRT.Interop;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
namespace WinSticker.Views;
public sealed partial class QuickPanelWindow : Window
{
    private readonly QuickPanelViewModel _viewModel;
    private readonly SettingsService _settingsService;
    private readonly ThemeService? _themeService;
    private AppWindow? _appWindow;
    private IntPtr _hwnd = IntPtr.Zero;
    private IntPtr _lastActiveHwnd = IntPtr.Zero;
    private const uint QuickPanelSubclassId = 101;
    private Win32Helper.SubclassProc? _subclassProc;
    private bool _isSubclassInstalled;
    private bool _hasPositioned;
    private bool _isWindowDragging;
    private bool _isWindowResizing;
    private Task<bool>? _hidePanelTask;
    private TaskCompletionSource<bool>? _hideAnimationCompletion;
    private bool _pasteInProgress;
    private bool _isClosed;
    private bool _refreshQueued;
    private bool _refreshing;
    private int _visibilityVersion;
    private string _resizeDirection = string.Empty;
    // Keep the icon tabs, header actions and the blank drag region on one row.
    private const int MinPanelWidth = 460;
    private const int MinPanelHeight = 420;
    private Win32Helper.POINT _interactionStartCursor;
    private RectInt32 _interactionStartBounds;
    private FrameworkElement? _windowInteractionElement;
    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint Reserved;
        public NativePoint MaxSize;
        public NativePoint MaxPosition;
        public NativePoint MinTrackSize;
        public NativePoint MaxTrackSize;
    }
    // Native backdrop controllers
    private MicaController? _micaController;
    private DesktopAcrylicController? _acrylicController;
    private SystemBackdropConfiguration? _backdropConfiguration;
    private ICompositionSupportsSystemBackdrop? _backdropTarget;
    private bool _micaControllerAttached;
    private bool _acrylicControllerAttached;
    private (bool IsDark, Windows.UI.Color Accent, string Material, double Opacity,
        double Intensity, string BorderStyle, string BorderColorMode)? _appliedMaterial;
    private const int DefaultPanelWidth = 520;
    private const int DefaultPanelHeight = 620;
    public bool IsPanelVisible { get; private set; }
    public QuickPanelViewModel ViewModel => _viewModel;
    public event EventHandler? SettingsRequested;
    public QuickPanelWindow(
        QuickPanelViewModel viewModel,
        SettingsService settingsService)
    {
        _viewModel = viewModel;
        _settingsService = settingsService;
        _themeService = (App.Current as App)?.ThemeService;
        InitializeComponent();
        RootGrid.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(RootGrid_PointerPressed), true);
        ClipboardView.KeyboardInputRequested += ClipboardView_KeyboardInputRequested;
        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        RootGrid.DataContext = _viewModel;
        ClipboardView.DataContext = _viewModel;
        NotesView.DataContext = _viewModel;
        ConfigureWindow();
        ApplyTheme();
        _viewModel.PasteItemAsync = PasteItemAsync;
        _viewModel.RequestClose += OnViewModelRequestClose;
        _viewModel.RequestOpenSettings += OnViewModelRequestOpenSettings;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _settingsService.SettingsChanged += OnAppearanceSettingsChanged;
        _settingsService.AppearancePreviewChanged += OnAppearanceSettingsChanged;
        if (_themeService is not null)
        {
            _themeService.AppearanceChanged += OnThemeServiceAppearanceChanged;
        }
        Activated += OnWindowActivated;
        Closed += OnWindowClosed;
        RootGrid.ActualThemeChanged += (_, _) => ApplyMaterialFromSettings();
        UpdateTabPresenter();
    }
    private void ConfigureWindow()
    {
        if (_appWindow is null) return;
        WindowShellState.TryApplyBorderlessResizableOverlappedPresenter(_appWindow);
        _appWindow.Resize(new SizeInt32(DefaultPanelWidth, DefaultPanelHeight));
        int extendedStyle = Win32Helper.GetWindowLong(_hwnd, Win32Helper.GWL_EXSTYLE);
        extendedStyle |= Win32Helper.WS_EX_TOOLWINDOW;
        extendedStyle |= Win32Helper.WS_EX_NOACTIVATE;
        Win32Helper.SetWindowLongPtr(_hwnd, Win32Helper.GWL_EXSTYLE, new IntPtr(extendedStyle));
        int style = Win32Helper.GetWindowLong(_hwnd, Win32Helper.GWL_STYLE);
        style &= ~(Win32Helper.WS_CAPTION | Win32Helper.WS_BORDER | Win32Helper.WS_DLGFRAME);
        style |= Win32Helper.WS_THICKFRAME;
        Win32Helper.SetWindowLong(_hwnd, Win32Helper.GWL_STYLE, style);
        // The subclass owns WM_NCCALCSIZE, so it must be listening before the
        // frame-change recalc runs or the first layout keeps the NC band.
        InstallSubclass();
        Win32Helper.SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            Win32Helper.SWP_NOMOVE | Win32Helper.SWP_NOSIZE |
            Win32Helper.SWP_NOACTIVATE | Win32Helper.SWP_FRAMECHANGED);
        Win32Helper.SetWindowBorderColor(_hwnd, unchecked((int)0xFFFFFFFE));
        // No ApplyFullWindowFrame here: the extended frame is managed by
        // ApplyMaterialFromSettings per material path (the legacy accent
        // blur needs it; WinUI backdrop paths must reset it or the panel
        // flashes its black DWM backing on every show).
        ApplyWindowCornerPreference();
        UpdateTopMost();
    }
    private void InstallSubclass()
    {
        if (_isSubclassInstalled || _hwnd == IntPtr.Zero) return;
        _subclassProc = CallbackDepth.WrapSubclassProc(SubclassProc);
        _isSubclassInstalled = Win32Helper.SetWindowSubclass(_hwnd, _subclassProc, QuickPanelSubclassId, UIntPtr.Zero);
    }
    private void RemoveSubclass()
    {
        if (!_isSubclassInstalled || _hwnd == IntPtr.Zero || _subclassProc is null) return;
        Win32Helper.RemoveWindowSubclass(_hwnd, _subclassProc, QuickPanelSubclassId);
        _isSubclassInstalled = false;
    }
    private IntPtr SubclassProc(IntPtr hWnd, uint uMsg, UIntPtr wParam, IntPtr lParam, UIntPtr uIdSubclass, UIntPtr dwRefData)
    {
        if (_preserveTargetFocus && uMsg == Win32Helper.WM_MOUSEACTIVATE)
        {
            return (IntPtr)Win32Helper.MA_NOACTIVATE;
        }
        if (_preserveTargetFocus && uMsg == 0x024B /* WM_POINTERACTIVATE */)
        {
            return (IntPtr)3; // PA_NOACTIVATE
        }
        if (uMsg == (uint)Win32Helper.WM_NCHITTEST)
        {
            if (TryGetEdgeResizeHitTest(hWnd, lParam, out int hitTest))
            {
                return (IntPtr)hitTest;
            }
        }
        else if (uMsg == (uint)Win32Helper.WM_NCCALCSIZE && wParam != UIntPtr.Zero)
        {
            // WS_THICKFRAME stays for the classic-input fallback hit-tests,
            // but DWM then reserves a non-client band (16px sides, 35px top)
            // whose boundary paints as black strips in front of the acrylic
            // backdrop. Claiming the frame rect for the client gives the
            // borderless look; the visible resize affordance is the manual
            // ResizeGrid grip layer (the pointer input stack never delivers
            // classic NC messages to windows covered by the XAML bridge).
            return IntPtr.Zero;
        }
        else if (uMsg == (uint)Win32Helper.WM_GETMINMAXINFO)
        {
            var minMaxInfo = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            double scale = Win32Helper.GetDpiScaleForWindow(hWnd, RootGrid.XamlRoot);
            minMaxInfo.MinTrackSize.X = Math.Max(minMaxInfo.MinTrackSize.X, (int)Math.Round(MinPanelWidth * scale));
            minMaxInfo.MinTrackSize.Y = Math.Max(minMaxInfo.MinTrackSize.Y, (int)Math.Round(MinPanelHeight * scale));
            Marshal.StructureToPtr(minMaxInfo, lParam, false);
            return IntPtr.Zero;
        }
        else if (uMsg == 0x0082 /* WM_NCDESTROY */)
        {
            RemoveSubclass();
        }
        return Win32Helper.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    /// <summary>
    /// Native resize hit codes for an 8px (dpi-scaled) band inside the
    /// window edges, for any classic-input path that still consults
    /// WM_NCHITTEST on the top-level window.
    /// </summary>
    private bool TryGetEdgeResizeHitTest(IntPtr window, IntPtr lParam, out int hitTest)
    {
        hitTest = 0;
        if (!Win32Helper.GetWindowRect(window, out var rect))
        {
            return false;
        }

        int x = unchecked((short)(long)lParam);
        int y = unchecked((short)((long)lParam >> 16));
        double scale = Win32Helper.GetDpiScaleForWindow(window, RootGrid.XamlRoot);
        int border = Math.Max(6, (int)Math.Round(8 * scale));
        bool onLeft = x >= rect.Left && x < rect.Left + border;
        bool onRight = x <= rect.Right && x > rect.Right - border;
        bool onTop = y >= rect.Top && y < rect.Top + border;
        bool onBottom = y <= rect.Bottom && y > rect.Bottom - border;
        if (onTop && onLeft) hitTest = Win32Helper.HTTOPLEFT;
        else if (onTop && onRight) hitTest = Win32Helper.HTTOPRIGHT;
        else if (onBottom && onLeft) hitTest = Win32Helper.HTBOTTOMLEFT;
        else if (onBottom && onRight) hitTest = Win32Helper.HTBOTTOMRIGHT;
        else if (onLeft) hitTest = Win32Helper.HTLEFT;
        else if (onRight) hitTest = Win32Helper.HTRIGHT;
        else if (onTop) hitTest = Win32Helper.HTTOP;
        else if (onBottom) hitTest = Win32Helper.HTBOTTOM;
        else return false;
        return true;
    }

    private void ResizeBorder_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element ||
            !e.GetCurrentPoint(element).Properties.IsLeftButtonPressed)
        {
            return;
        }

        string direction = element.Tag as string ?? string.Empty;
        if (string.IsNullOrEmpty(direction) || !TryBeginResizeInteraction(element, e))
        {
            return;
        }

        _resizeDirection = direction;
        _isWindowResizing = true;
        e.Handled = true;
    }

    private bool TryBeginResizeInteraction(FrameworkElement element, PointerRoutedEventArgs e)
    {
        bool anchored = Win32Helper.TryGetPointerScreenPoint(_hwnd, RootGrid, e, out _interactionStartCursor) ||
                        Win32Helper.GetCursorPos(out _interactionStartCursor);
        if (!anchored || !Win32Helper.GetWindowRect(_hwnd, out var rect))
        {
            return false;
        }

        _interactionStartBounds = new RectInt32(
            rect.Left,
            rect.Top,
            rect.Right - rect.Left,
            rect.Bottom - rect.Top);
        _windowInteractionElement = element;
        if (!element.CapturePointer(e.Pointer))
        {
            _windowInteractionElement = null;
            return false;
        }

        return true;
    }

    private void ResizeInteraction_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isWindowResizing || _appWindow is null)
        {
            return;
        }

        if (!Win32Helper.TryGetPointerScreenPoint(_hwnd, RootGrid, e, out var cursor) &&
            !Win32Helper.GetCursorPos(out cursor))
        {
            return;
        }

        int deltaX = cursor.X - _interactionStartCursor.X;
        int deltaY = cursor.Y - _interactionStartCursor.Y;
        ApplyResizeDelta(deltaX, deltaY);
        e.Handled = true;
    }

    private void ApplyResizeDelta(int deltaX, int deltaY)
    {
        if (_appWindow is null)
        {
            return;
        }

        int x = _interactionStartBounds.X;
        int y = _interactionStartBounds.Y;
        int width = _interactionStartBounds.Width;
        int height = _interactionStartBounds.Height;
        double scale = Win32Helper.GetDpiScaleForWindow(_hwnd, RootGrid.XamlRoot);
        int minWidth = (int)Math.Round(MinPanelWidth * scale);
        int minHeight = (int)Math.Round(MinPanelHeight * scale);

        if (_resizeDirection.Contains("Right", StringComparison.Ordinal))
        {
            width = Math.Max(minWidth, width + deltaX);
        }
        else if (_resizeDirection.Contains("Left", StringComparison.Ordinal))
        {
            int right = x + width;
            width = Math.Max(minWidth, width - deltaX);
            x = right - width;
        }

        if (_resizeDirection.Contains("Bottom", StringComparison.Ordinal))
        {
            height = Math.Max(minHeight, height + deltaY);
        }
        else if (_resizeDirection.Contains("Top", StringComparison.Ordinal))
        {
            int bottom = y + height;
            height = Math.Max(minHeight, height - deltaY);
            y = bottom - height;
        }

        _appWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private void ResizeInteraction_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        CompleteResizeInteraction(e.Pointer);
        e.Handled = true;
    }

    private void ResizeInteraction_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        CompleteResizeInteraction(e.Pointer);
    }

    private void CompleteResizeInteraction(Pointer pointer)
    {
        if (!_isWindowResizing)
        {
            return;
        }

        _isWindowResizing = false;
        _resizeDirection = string.Empty;
        _windowInteractionElement?.ReleasePointerCapture(pointer);
        _windowInteractionElement = null;
    }

    private void ResizeBorder_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element)
        {
            return;
        }

        var shape = (element.Tag as string) switch
        {
            "Left" or "Right" => Microsoft.UI.Input.InputSystemCursorShape.SizeWestEast,
            "Top" or "Bottom" => Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth,
            "TopLeft" or "BottomRight" => Microsoft.UI.Input.InputSystemCursorShape.SizeNorthwestSoutheast,
            "TopRight" or "BottomLeft" => Microsoft.UI.Input.InputSystemCursorShape.SizeNortheastSouthwest,
            _ => Microsoft.UI.Input.InputSystemCursorShape.Arrow
        };
        UiElementCursorHelper.SetCursor(element, shape);
    }


    /// <summary>
    /// WinUI hosts XAML input in a DesktopChildSiteBridge child that covers
    /// the whole client area once WM_NCCALCSIZE claims the frame rect, and
    /// the pointer input stack delivers no classic NC messages to anything
    /// under that bridge (verified empirically: WM_NCHITTEST /
    /// WM_NCLBUTTONDOWN / WM_NCPOINTERDOWN never arrive during real edge
    /// drags). Native NC resize is therefore unreachable borderless here;
    /// the ResizeGrid grip layer implements resize manually instead.
    /// </summary>
    private void Header_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not FrameworkElement element ||
            !e.GetCurrentPoint(element).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.OriginalSource is DependencyObject dep &&
            (TryFindAncestor<ButtonBase>(dep, out _) || TryFindAncestor<TextBox>(dep, out _)))
        {
            return;
        }

        if (!TryBeginWindowDrag(element, e))
        {
            return;
        }

        e.Handled = true;
    }

    private bool TryBeginWindowDrag(FrameworkElement element, PointerRoutedEventArgs e)
    {
        bool anchored = Win32Helper.TryGetPointerScreenPoint(_hwnd, RootGrid, e, out _interactionStartCursor) ||
                        Win32Helper.GetCursorPos(out _interactionStartCursor);
        if (!anchored || !Win32Helper.GetWindowRect(_hwnd, out var rect))
        {
            return false;
        }

        _interactionStartBounds = new RectInt32(
            rect.Left,
            rect.Top,
            rect.Right - rect.Left,
            rect.Bottom - rect.Top);
        _windowInteractionElement = element;
        if (!element.CapturePointer(e.Pointer))
        {
            _windowInteractionElement = null;
            return false;
        }

        _isWindowDragging = true;
        return true;
    }

    private void Header_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isWindowDragging || _appWindow is null)
        {
            return;
        }

        if (!Win32Helper.TryGetPointerScreenPoint(_hwnd, RootGrid, e, out var cursor) &&
            !Win32Helper.GetCursorPos(out cursor))
        {
            return;
        }

        int deltaX = cursor.X - _interactionStartCursor.X;
        int deltaY = cursor.Y - _interactionStartCursor.Y;

        _appWindow.Move(new PointInt32(
            _interactionStartBounds.X + deltaX,
            _interactionStartBounds.Y + deltaY));

        e.Handled = true;
    }

    private void Header_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        EndWindowDrag(e);
        e.Handled = true;
    }

    private void Header_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        EndWindowDrag(e);
    }

    private void EndWindowDrag(PointerRoutedEventArgs? e)
    {
        if (!_isWindowDragging)
        {
            return;
        }

        _isWindowDragging = false;
        if (_windowInteractionElement is not null && e is not null)
        {
            try
            {
                _windowInteractionElement.ReleasePointerCapture(e.Pointer);
            }
            catch (Exception ex)
            {
                App.Log($"[QuickPanel] Pointer capture release failed: {ex.Message}");
            }
        }

        _windowInteractionElement = null;
    }

    private static bool TryFindAncestor<T>(DependencyObject? source, out T result) where T : DependencyObject
    {
        var current = source;
        while (current is not null)
        {
            if (current is T typed)
            {
                result = typed;
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        result = null!;
        return false;
    }

    private void UpdateTopMost()
    {
        // A transient panel must remain above the focused application even
        // though it deliberately does not become the foreground window.
        bool stayAboveTarget = _viewModel.IsPinned || IsPanelVisible;
        if (_appWindow?.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = stayAboveTarget;
        }
        if (_hwnd != IntPtr.Zero)
        {
            IntPtr insertAfter = stayAboveTarget ? Win32Helper.HWND_TOPMOST : Win32Helper.HWND_NOTOPMOST;
            Win32Helper.SetWindowPos(_hwnd, insertAfter, 0, 0, 0, 0,
                Win32Helper.SWP_NOMOVE | Win32Helper.SWP_NOSIZE | Win32Helper.SWP_NOACTIVATE);
        }
    }
    private void ApplyWindowCornerPreference()
    {
        string effectivePreference = WindowsCompatibilityService.ResolveEffectiveWidgetCornerPreference(
            _settingsService.Settings.WidgetShell.WidgetCornerPreference);
        int cornerPreference = effectivePreference switch
        {
            SettingsService.WidgetCornerPreferenceSquare => Win32Helper.DWMWCP_DONOTROUND,
            SettingsService.WidgetCornerPreferenceSmall => Win32Helper.DWMWCP_ROUNDSMALL,
            _ => Win32Helper.DWMWCP_ROUND
        };
        Win32Helper.TrySetDwmWindowAttribute(
            _hwnd, Win32Helper.DWMWA_WINDOW_CORNER_PREFERENCE,
            ref cornerPreference);
        PopupBorderOverlay.CornerRadius = cornerPreference switch
        {
            Win32Helper.DWMWCP_DONOTROUND => new CornerRadius(0),
            Win32Helper.DWMWCP_ROUNDSMALL => new CornerRadius(4),
            _ => new CornerRadius(8)
        };
    }
    public void ShowPanel()
    {
        if (_isClosed) return;
        using var timing = PerformanceLogger.Measure("QuickPanel.Show");
        _visibilityVersion++;
        _hideAnimationCompletion?.TrySetResult(false);
        var fg = Win32Helper.GetForegroundWindow();
        if (fg != IntPtr.Zero && fg != _hwnd)
        {
            _lastActiveHwnd = fg;
        }
        if (!_hasPositioned)
        {
            PositionOnScreen();
            _hasPositioned = true;
        }
        ApplyMaterialFromSettings();
        PopupHideStoryboard.Stop();
        PopupShowStoryboard.Stop();
        PopupTranslateTransform.Y = 4;
        SetPreserveTargetFocus(_viewModel.ActiveTab == QuickPanelTab.Clipboard);
        // The panel is reused between summons, so reset the history scroll to
        // the newest record before it becomes visible.
        ClipboardView.ScrollHistoryToTop();
        _appWindow?.Show(activateWindow: !_preserveTargetFocus);
        IsPanelVisible = true;
        UpdateTopMost();
        if (!_preserveTargetFocus) ActivateForEditing();
        StartInputMonitoring();
        PopupShowStoryboard.Begin();
        // A cached store can complete synchronously. Refreshing here would
        // rebuild bound controls before XAML has presented the window at all.
        if (!_refreshQueued)
        {
            _refreshQueued = true;
            CompositionTarget.Rendering += OnPanelRendering;
        }
    }
    private void OnPanelRendering(object? sender, object args)
    {
        CancelQueuedRefresh();
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, RefreshPanelAsync);
    }
    private void CancelQueuedRefresh()
    {
        if (!_refreshQueued) return;
        CompositionTarget.Rendering -= OnPanelRendering;
        _refreshQueued = false;
    }
    private async void RefreshPanelAsync()
    {
        if (_isClosed || !IsPanelVisible || _refreshing) return;
        _refreshing = true;
        using var timing = PerformanceLogger.Measure("QuickPanel.Refresh");
        try
        {
            await _viewModel.RefreshAllAsync();
            if (!_isClosed && IsPanelVisible && _viewModel.ActiveTab == QuickPanelTab.Clipboard)
            {
                DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (!_isClosed && IsPanelVisible && _viewModel.ActiveTab == QuickPanelTab.Clipboard)
                        ClipboardView.ScrollHistoryToTop();
                });
            }
        }
        catch (Exception ex)
        {
            App.Log($"[QuickPanel] Refresh failed: {ex}");
        }
        finally { _refreshing = false; }
    }
    public async void HidePanel()
    {
        try { await HidePanelAsync(); }
        catch (Exception ex) { App.Log($"[QuickPanel] Hide failed: {ex}"); }
    }
    private Task<bool> HidePanelAsync(bool animate = true)
    {
        if (_hidePanelTask is { IsCompleted: false }) return _hidePanelTask;
        return _hidePanelTask = HidePanelCoreAsync(animate);
    }
    private async Task<bool> HidePanelCoreAsync(bool animate)
    {
        if (!IsPanelVisible) return true;
        int version = ++_visibilityVersion;
        NotesView.FlushEditor();
        if (!await _viewModel.TrySaveCurrentNoteAsync()) return false;
        if (_isClosed || version != _visibilityVersion) return false;
        IsPanelVisible = false;
        StopInputMonitoring();
        CancelQueuedRefresh();
        PopupShowStoryboard.Stop();
        PopupHideStoryboard.Stop();
        if (!animate)
        {
            _appWindow?.Hide();
            UpdateTopMost();
            return true;
        }
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _hideAnimationCompletion = completion;
        PopupHideStoryboard.Completed -= OnPopupHideCompleted;
        PopupHideStoryboard.Completed += OnPopupHideCompleted;
        PopupHideStoryboard.Begin();
        return await completion.Task;
    }
    private void OnPopupHideCompleted(object? sender, object e)
    {
        PopupHideStoryboard.Completed -= OnPopupHideCompleted;
        if (!IsPanelVisible)
        {
            _appWindow?.Hide();
            UpdateTopMost();
            _hideAnimationCompletion?.TrySetResult(true);
        }
    }
    public void TogglePanel()
    {
        if (IsPanelVisible)
        {
            HidePanel();
        }
        else
        {
            ShowPanel();
        }
    }
    private void PositionOnScreen()
    {
        if (_appWindow is null) return;
        var displayArea = DisplayArea.GetFromWindowId(
            _appWindow.Id, DisplayAreaFallback.Primary);
        int workWidth = displayArea.WorkArea.Width;
        int workHeight = displayArea.WorkArea.Height;
        int workLeft = displayArea.WorkArea.X;
        int workTop = displayArea.WorkArea.Y;
        int currentWidth = _appWindow.Size.Width > 0 ? _appWindow.Size.Width : DefaultPanelWidth;
        int x = workLeft + (workWidth - currentWidth) / 2;
        int y = workTop + (int)(workHeight * 0.20);
        _appWindow.Move(new PointInt32(x, y));
    }
    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_backdropConfiguration is not null)
        {
            _backdropConfiguration.IsInputActive =
                args.WindowActivationState != WindowActivationState.Deactivated;
        }
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            // Show(false) is allowed to report an inactive window. In that
            // mode outside clicks and foreground changes own dismissal;
            // deactivation alone does not mean the user left the panel.
            if (!_preserveTargetFocus && !_viewModel.IsPinned && IsPanelVisible && !_pasteInProgress)
            {
                HidePanel();
            }
        }
    }
    private async Task PasteItemAsync(QuickCaptureItem item)
    {
        if (_pasteInProgress || !IsPanelVisible) return;
        _pasteInProgress = true;
        var targetHwnd = _lastActiveHwnd;
        int requestVersion = _visibilityVersion;
        try
        {
            if (!await _viewModel.TryCopyClipboardItemAsync(item)) return;
            if (_isClosed || !IsPanelVisible || requestVersion != _visibilityVersion) return;
            // Restore only if the panel owns foreground. Never take focus from
            // another application the user switched to during clipboard I/O.
            var paste = new QuickPanelPasteService(new QuickPanelPasteDesktop(_hwnd));
            if (!await paste.PrepareTargetAsync(targetHwnd))
            {
                _viewModel.ShowToast("目标输入窗口已切换，请重新打开快捷面板后粘贴");
                return;
            }
            if (_isClosed || !IsPanelVisible || requestVersion != _visibilityVersion) return;
            if (!_viewModel.IsPinned && !await HidePanelAsync(animate: false)) return;
            int version = _visibilityVersion;
            bool success = await paste.SendPasteAsync(targetHwnd,
                () => !_isClosed && version == _visibilityVersion);
            if (!success) _viewModel.ShowToast("未能粘贴到目标窗口，内容已复制，可手动粘贴");
        }
        catch (Exception ex)
        {
            App.Log($"[QuickPanel] Paste failed: {ex}");
            _viewModel.ShowToast("粘贴失败，内容已复制，可手动粘贴");
        }
        finally { _pasteInProgress = false; }
    }
    private void OnViewModelRequestClose(object? sender, EventArgs e)
    {
        HidePanel();
    }
    private void OnViewModelRequestOpenSettings(object? sender, EventArgs e)
    {
        HidePanel();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }
    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QuickPanelViewModel.StatusMessage) && !string.IsNullOrEmpty(_viewModel.StatusMessage))
        {
            StatusInfoBar.Message = _viewModel.StatusMessage;
            StatusInfoBar.IsOpen = true;
            var timer = DispatcherQueue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2.5);
            timer.IsRepeating = false;
            timer.Tick += (s, args) =>
            {
                StatusInfoBar.IsOpen = false;
                timer.Stop();
            };
            timer.Start();
        }
        else if (e.PropertyName == nameof(QuickPanelViewModel.ActiveTab))
        {
            UpdateTabPresenter();
        }
        else if (e.PropertyName == nameof(QuickPanelViewModel.IsPinned))
        {
            if (PinButton.IsChecked != _viewModel.IsPinned)
            {
                PinButton.IsChecked = _viewModel.IsPinned;
            }
            UpdateTopMost();
        }
    }
    private void UpdateTabPresenter()
    {
        using var timing = PerformanceLogger.Measure("QuickPanel.SwitchTab", _viewModel.ActiveTab.ToString());
        TodoTabItem.Visibility = _viewModel.IsTabVisible(QuickPanelTab.Todo) ? Visibility.Visible : Visibility.Collapsed;
        NotesTabItem.Visibility = _viewModel.IsTabVisible(QuickPanelTab.Notes) ? Visibility.Visible : Visibility.Collapsed;
        MainTabSegmented.SelectedItem = _viewModel.ActiveTab switch
        {
            QuickPanelTab.Todo => TodoTabItem,
            QuickPanelTab.Notes => NotesTabItem,
            _ => ClipboardTabItem
        };
        ClipboardView.Visibility = _viewModel.ActiveTab == QuickPanelTab.Clipboard ? Visibility.Visible : Visibility.Collapsed;
        TodoViewHost.Visibility = _viewModel.ActiveTab == QuickPanelTab.Todo ? Visibility.Visible : Visibility.Collapsed;
        NotesView.Visibility = _viewModel.ActiveTab == QuickPanelTab.Notes ? Visibility.Visible : Visibility.Collapsed;
        if (IsPanelVisible && _viewModel.ActiveTab != QuickPanelTab.Clipboard) ActivateForEditing();
        if (_viewModel.ActiveTab == QuickPanelTab.Todo)
        {
            // Let navigation paint before constructing the shared task editor.
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, EnsureTodoContent);
        }
    }

    private Controls.WidgetContents.TodoWidgetContent? _todoContent;

    /// <summary>
    /// Materializes the shared Todo component (TodoWidgetContent +
    /// TodoWidgetViewModel) inside the panel the first time the Todo tab is
    /// opened. Its own view model talks to the same TodoWidgetStore through
    /// TodoRepository, so edits here and on the desktop stay in sync.
    /// </summary>
    private void EnsureTodoContent()
    {
        if (_isClosed || _viewModel.ActiveTab != QuickPanelTab.Todo || _todoContent is not null)
        {
            return;
        }

        var config = _settingsService.Settings.WidgetLayout.Widgets
            .FirstOrDefault(w => w.WidgetKind == WidgetKind.Todo && !w.IsDisabled)
            ?? new WidgetConfig { Id = "todo", WidgetKind = WidgetKind.Todo };
        var localizationService = (App.Current as App)?.LocalizationService;
        if (localizationService is null)
        {
            return;
        }

        var viewModel = new TodoWidgetViewModel(
            new TodoWidgetStore(config.Id), localizationService, config, _settingsService);
        var content = new Controls.WidgetContents.TodoWidgetContent(viewModel);
        _todoContent = content;
        TodoViewHost.Content = content;
        InitializeTodoAsync(viewModel);
    }
    private async void InitializeTodoAsync(TodoWidgetViewModel viewModel)
    {
        using var timing = PerformanceLogger.Measure("QuickPanel.InitializeTodo");
        try { await viewModel.InitializeAsync(); }
        catch (Exception ex) { App.Log($"[QuickPanel] Todo initialization failed: {ex}"); }
    }
    private void MainTabSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MainTabSegmented?.SelectedItem is not SegmentedItem item) return;
        _viewModel.SelectTab((item.Tag as string) switch
        {
            "Todo" => QuickPanelTab.Todo,
            "Notes" => QuickPanelTab.Notes,
            _ => QuickPanelTab.Clipboard
        });
    }
    private void PinButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.IsPinned = PinButton.IsChecked == true;
        UpdateTopMost();
    }
    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.OpenSettings();
    }
    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        HidePanel();
    }
    private void RootGrid_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            HidePanel();
            return;
        }
        if (e.Key == VirtualKey.Tab && Win32Helper.IsKeyPressed(VirtualKey.Control))
        {
            e.Handled = true;
            bool backward = Win32Helper.IsKeyPressed(VirtualKey.Shift);
            _viewModel.CycleTab(backward);
        }
    }
    #region Theming & Backdrop
    private void OnAppearanceSettingsChanged()
    {
        void ApplyAppearance()
        {
            UpdateTabPresenter();
            ApplyWindowCornerPreference();
            if (IsPanelVisible)
            {
                ApplyMaterialFromSettings();
            }
        }
        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyAppearance();
        }
        else
        {
            DispatcherQueue.TryEnqueue(ApplyAppearance);
        }
    }
    private void OnThemeServiceAppearanceChanged()
    {
        if (DispatcherQueue.HasThreadAccess)
        {
            ApplyTheme();
        }
        else
        {
            DispatcherQueue.TryEnqueue(ApplyTheme);
        }
    }
    private void ApplyTheme()
    {
        ElementTheme desiredTheme = _themeService?.CurrentTheme ?? ElementTheme.Default;
        RootGrid.RequestedTheme = desiredTheme;
        ApplyMaterialFromSettings();
    }
    private void ApplyMaterialFromSettings()
    {
        if (_hwnd == IntPtr.Zero) return;
        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;
        var accentColor = _themeService?.GetEffectiveAccentColor()
                          ?? AccentColorHelper.DefaultAccentColor;
        string materialType = WindowsCompatibilityService.ResolveWidgetMaterialType(
            _settingsService.Settings.WidgetShell.WidgetMaterialType);
        double surfaceOpacity = Math.Clamp(_settingsService.Settings.WidgetShell.WidgetOpacity, 0.0, 1.0);
        double materialIntensity = Math.Clamp(_settingsService.Settings.WidgetShell.WidgetMaterialIntensity, 0.0, 1.0);
        var appearance = (isDark, accentColor, materialType, surfaceOpacity, materialIntensity,
            _settingsService.Settings.WidgetShell.WidgetBorderStyle,
            _settingsService.Settings.WidgetShell.WidgetBorderColorMode);
        if (_appliedMaterial is { } applied && applied.Equals(appearance)) return;
        using var timing = PerformanceLogger.Measure("QuickPanel.ApplyMaterial", materialType);
        bool succeeded = false;
        try
        {
            Win32Helper.SetWindowTheme(_hwnd, isDark);
            int backdropType;
            bool controllerApplied = false;
            if (materialType is SettingsService.WidgetMaterialTypeSolid)
            {
                DetachAcrylicControllerTarget();
                DetachMicaControllerTarget();
                backdropType = Win32Helper.DWMSBT_NONE;
                Win32Helper.TrySetDwmWindowAttribute(_hwnd, Win32Helper.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType);
                Win32Helper.DisableAccentPolicy(_hwnd);
                Win32Helper.ResetWindowFrame(_hwnd);
                RootGrid.Background = new SolidColorBrush(
                    BuildOpaquePopupSurfaceColor(isDark, accentColor, materialIntensity));
            }
            else
            {
                // In Windows Fluent Design, flyouts and popovers always use Desktop Acrylic Base
                // with tuned tint and luminosity to prevent underlying light from washing out text.
                controllerApplied = ApplyAcrylicController(
                    isDark,
                    BuildNativeBackdropTintColor(isDark, accentColor, materialIntensity),
                    surfaceOpacity,
                    useBase: true);
            }
            if (controllerApplied)
            {
                backdropType = Win32Helper.DWMSBT_NONE;
                Win32Helper.TrySetDwmWindowAttribute(_hwnd, Win32Helper.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType);
                Win32Helper.DisableAccentPolicy(_hwnd);
                Win32Helper.ResetWindowFrame(_hwnd);
                RootGrid.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            }
            else if (materialType is SettingsService.WidgetMaterialTypeSolid)
            {
                // Handled above
            }
            else
            {
                backdropType = Win32Helper.DWMSBT_TRANSIENTWINDOW;
                Win32Helper.TrySetDwmWindowAttribute(_hwnd, Win32Helper.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropType);
                DetachAcrylicControllerTarget();
                DetachMicaControllerTarget();
                // The legacy accent-blur path composites through the DWM
                // extended frame; every other path resets it because its
                // un-presented backing paints black on show.
                Win32Helper.ApplyFullWindowFrame(_hwnd);
                double accentOpacity = Math.Clamp(surfaceOpacity * 0.52, 0.35, 0.60);
                Win32Helper.ApplyAccentBlur(
                    _hwnd,
                    BuildNativeBackdropTintColor(isDark, accentColor, materialIntensity),
                    accentOpacity,
                    true);
                RootGrid.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x01, 0x00, 0x00, 0x00));
            }
            succeeded = true;
        }
        catch (Exception ex)
        {
            App.Log($"[QuickPanel] ApplyMaterialFromSettings fallback: {ex.Message}");
            DisposeAcrylicController();
            DisposeMicaController();
            Win32Helper.ResetWindowFrame(_hwnd);
            RootGrid.Background = new SolidColorBrush(
                BuildOpaquePopupSurfaceColor(isDark, accentColor, materialIntensity));
        }
        var (thickness, borderColor) = GetPopupBorderVisuals(isDark, accentColor);
        PopupBorderOverlay.BorderThickness = new Thickness(thickness);
        PopupBorderOverlay.BorderBrush = borderColor.A == 0 ? null : new SolidColorBrush(borderColor);
        _appliedMaterial = succeeded ? appearance : null;
    }
    private static Windows.UI.Color BuildNativeBackdropTintColor(
        bool isDark, Windows.UI.Color accentColor, double materialIntensity)
    {
        var baseColor = isDark
            ? Windows.UI.Color.FromArgb(0xFF, 0x1E, 0x20, 0x24)
            : Windows.UI.Color.FromArgb(0xFF, 0xF6, 0xF7, 0xF9);
        double accentMix = 0.07 * materialIntensity;
        return BlendColors(baseColor, accentColor, accentMix);
    }
    private bool ApplyMicaController(bool isDark, Windows.UI.Color tintColor, bool useAlt)
    {
        if (!WindowsCompatibilityService.SupportsMica)
        {
            DisposeMicaController();
            return false;
        }
        _backdropTarget ??= this.As<ICompositionSupportsSystemBackdrop>();
        _backdropConfiguration ??= new SystemBackdropConfiguration();
        _backdropConfiguration.IsInputActive = true;
        _backdropConfiguration.Theme = isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        MicaKind kind = useAlt ? MicaKind.BaseAlt : MicaKind.Base;
        _micaController ??= new MicaController { Kind = kind };
        if (_micaController.Kind != kind)
        {
            _micaController.Kind = kind;
        }
        DetachAcrylicControllerTarget();
        if (!_micaControllerAttached)
        {
            if (!_micaController.AddSystemBackdropTarget(_backdropTarget))
            {
                DisposeMicaController();
                return false;
            }
            _micaControllerAttached = true;
            _micaController.SetSystemBackdropConfiguration(_backdropConfiguration);
        }
        _micaController.TintColor = tintColor;
        _micaController.FallbackColor = useAlt
            ? isDark ? Windows.UI.Color.FromArgb(0xFF, 0x16, 0x18, 0x1D) : Windows.UI.Color.FromArgb(0xFF, 0xE8, 0xEA, 0xEF)
            : isDark ? Windows.UI.Color.FromArgb(0xFF, 0x20, 0x22, 0x26) : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
        double intensity = Math.Clamp(_settingsService.Settings.WidgetShell.WidgetMaterialIntensity, 0.0, 1.0);
        double tintOpacity = useAlt ? Lerp(0.28, 0.82, intensity) : Lerp(0.04, 0.46, intensity);
        double luminosityOpacity = useAlt
            ? Lerp(isDark ? 0.34 : 0.42, isDark ? 0.72 : 0.76, intensity)
            : Lerp(isDark ? 0.78 : 0.82, isDark ? 0.94 : 0.96, intensity);
        _micaController.TintOpacity = (float)tintOpacity;
        _micaController.LuminosityOpacity = (float)luminosityOpacity;
        return true;
    }
    private bool ApplyAcrylicController(bool isDark, Windows.UI.Color tintColor, double surfaceOpacity, bool useBase)
    {
        if (!WindowsCompatibilityService.SupportsDesktopAcrylic)
        {
            DisposeAcrylicController();
            return false;
        }
        _backdropTarget ??= this.As<ICompositionSupportsSystemBackdrop>();
        _backdropConfiguration ??= new SystemBackdropConfiguration();
        _backdropConfiguration.IsInputActive = true;
        _backdropConfiguration.Theme = isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        if (_acrylicController?.IsClosed == true)
        {
            DisposeAcrylicController();
        }
        DesktopAcrylicKind kind = DesktopAcrylicKind.Base;
        _acrylicController ??= new DesktopAcrylicController { Kind = kind };
        if (_acrylicController.Kind != kind)
        {
            _acrylicController.Kind = kind;
        }
        DetachMicaControllerTarget();
        if (!_acrylicControllerAttached)
        {
            if (!_acrylicController.AddSystemBackdropTarget(_backdropTarget))
            {
                DisposeAcrylicController();
                return false;
            }
            _acrylicControllerAttached = true;
            _acrylicController.SetSystemBackdropConfiguration(_backdropConfiguration);
        }
        _acrylicController.TintColor = tintColor;
        _acrylicController.FallbackColor = isDark
            ? Windows.UI.Color.FromArgb(0xFF, 0x20, 0x22, 0x26)
            : Windows.UI.Color.FromArgb(0xFF, 0xF3, 0xF3, 0xF3);
        double intensity = Math.Clamp(_settingsService.Settings.WidgetShell.WidgetMaterialIntensity, 0.0, 1.0);
        double surfaceStrength = Lerp(0.5, 1.0, Math.Clamp(surfaceOpacity, 0.0, 1.0));
        // Tune outer acrylic backdrop to have a visible frosted glass translucency,
        // while the internal Layer-on-Acrylic cards guarantee text readability.
        double tintOpacity = isDark
            ? Lerp(0.42, 0.58, intensity) * surfaceStrength
            : Lerp(0.35, 0.52, intensity) * surfaceStrength;
        double luminosityOpacity = isDark
            ? Lerp(0.60, 0.76, intensity) * surfaceStrength
            : Lerp(0.64, 0.80, intensity) * surfaceStrength;
        _acrylicController.TintOpacity = (float)Math.Clamp(tintOpacity, 0.0, 1.0);
        _acrylicController.LuminosityOpacity = (float)Math.Clamp(luminosityOpacity, 0.0, 1.0);
        return true;
    }
    private void DisposeMicaController()
    {
        if (_micaController is null) return;
        try
        {
            _micaController.RemoveAllSystemBackdropTargets();
            _micaController.Dispose();
        }
        catch { }
        finally
        {
            _micaController = null;
            _micaControllerAttached = false;
        }
    }
    private void DisposeAcrylicController()
    {
        if (_acrylicController is null) return;
        try
        {
            _acrylicController.RemoveAllSystemBackdropTargets();
            _acrylicController.Dispose();
        }
        catch { }
        finally
        {
            _acrylicController = null;
            _acrylicControllerAttached = false;
        }
    }
    private void DetachMicaControllerTarget()
    {
        if (_micaController is not null && _micaControllerAttached)
        {
            try { _micaController.RemoveAllSystemBackdropTargets(); } catch { }
            _micaControllerAttached = false;
        }
    }
    private void DetachAcrylicControllerTarget()
    {
        if (_acrylicController is not null && _acrylicControllerAttached)
        {
            try { _acrylicController.RemoveAllSystemBackdropTargets(); } catch { }
            _acrylicControllerAttached = false;
        }
    }
    private (double Thickness, Windows.UI.Color BorderColor) GetPopupBorderVisuals(
        bool isDark, Windows.UI.Color accentColor)
    {
        string borderStyle = _settingsService.Settings.WidgetShell.WidgetBorderStyle;
        string colorMode = _settingsService.Settings.WidgetShell.WidgetBorderColorMode;
        var (thickness, alpha) = borderStyle switch
        {
            SettingsService.WidgetBorderStyleMedium => (1.2d, (byte)0x30),
            SettingsService.WidgetBorderStyleThick => (1.6d, (byte)0x48),
            SettingsService.WidgetBorderStyleNone => (0d, (byte)0),
            _ => (0.8d, (byte)0x18)
        };
        if (colorMode == SettingsService.WidgetBorderColorModeNone)
        {
            return (0d, Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }
        bool useAccent = colorMode == SettingsService.WidgetBorderColorModeAccent;
        byte borderAlpha = useAccent ? (byte)Math.Clamp(Math.Round(alpha * 1.35), 0, 255) : alpha;
        byte red = useAccent ? accentColor.R : isDark ? (byte)0xFF : (byte)0x00;
        byte green = useAccent ? accentColor.G : isDark ? (byte)0xFF : (byte)0x00;
        byte blue = useAccent ? accentColor.B : isDark ? (byte)0xFF : (byte)0x00;
        return (thickness, Windows.UI.Color.FromArgb(borderAlpha, red, green, blue));
    }
    private static Windows.UI.Color BuildOpaquePopupSurfaceColor(
        bool isDark, Windows.UI.Color accentColor, double materialIntensity)
    {
        var baseColor = isDark
            ? Windows.UI.Color.FromArgb(0xFF, 0x21, 0x24, 0x2A)
            : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF);
        double accentMix = 0.05 * materialIntensity;
        return BlendColors(baseColor, accentColor, accentMix);
    }
    private static Windows.UI.Color BlendColors(Windows.UI.Color from, Windows.UI.Color to, double amount)
    {
        amount = Math.Clamp(amount, 0.0, 1.0);
        return Windows.UI.Color.FromArgb(
            (byte)(from.A + (to.A - from.A) * amount),
            (byte)(from.R + (to.R - from.R) * amount),
            (byte)(from.G + (to.G - from.G) * amount),
            (byte)(from.B + (to.B - from.B) * amount));
    }
    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0.0, 1.0);
    #endregion
    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        StopInputMonitoring();
        _hideAnimationCompletion?.TrySetResult(false);
        ClipboardView.KeyboardInputRequested -= ClipboardView_KeyboardInputRequested;
        CancelQueuedRefresh();
        PopupHideStoryboard.Completed -= OnPopupHideCompleted;
        RemoveSubclass();
        _todoContent?.ViewModel?.Dispose();
        _viewModel.PasteItemAsync = null;
        _viewModel.RequestClose -= OnViewModelRequestClose;
        _viewModel.RequestOpenSettings -= OnViewModelRequestOpenSettings;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _settingsService.SettingsChanged -= OnAppearanceSettingsChanged;
        _settingsService.AppearancePreviewChanged -= OnAppearanceSettingsChanged;
        if (_themeService is not null)
        {
            _themeService.AppearanceChanged -= OnThemeServiceAppearanceChanged;
        }
        DisposeMicaController();
        DisposeAcrylicController();
    }
}
