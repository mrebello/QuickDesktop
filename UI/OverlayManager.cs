using QuickDesktop.Models;
using QuickDesktop.Native;
using QuickDesktop.Services;

namespace QuickDesktop.UI;

internal sealed class OverlayManager : IDisposable
{
    private readonly AppSettings _settings;
    private readonly DesktopReaderService _desktopReader = new();
    private readonly WallpaperService _wallpaperService = new();
    private readonly SynchronizationContext? _uiContext;

    private readonly List<DesktopOverlayForm> _forms = [];
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly System.Windows.Forms.Timer _refreshDebounceTimer;
    private readonly System.Windows.Forms.Timer _deactivateCheckTimer;

    private DesktopSnapshot? _currentSnapshot;
    private Dictionary<string, Bitmap> _currentWallpapers = [];

    private bool _isVisible;
    private bool _isRefreshing;
    private bool _suppressAutoHide;
    private DateTime _lastShownUtc = DateTime.MinValue;

    public bool IsOverlayVisible => _isVisible;

    public event EventHandler? OpenSettingsRequested;

    public OverlayManager(AppSettings settings)
    {
        _settings = settings;
        _uiContext = SynchronizationContext.Current;

        _refreshDebounceTimer = new System.Windows.Forms.Timer { Interval = 450 };
        _refreshDebounceTimer.Tick += (_, _) =>
        {
            _refreshDebounceTimer.Stop();
            if (_isVisible)
                RefreshDesktopAsync();
            else
                PreloadInBackground();
        };

        _deactivateCheckTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _deactivateCheckTimer.Tick += (_, _) =>
        {
            _deactivateCheckTimer.Stop();
            CheckAutoHideAfterDeactivate();
        };

        SetupDesktopWatchers();
        RebuildOverlayForms();
        PreloadInBackground();
    }

    public void ToggleOverlay()
    {
        if (_isVisible)
            HideOverlay();
        else
            ShowOverlay();
    }

    public void ShowOverlay()
    {
        if (_isVisible) return;

        // Rebuild forms if monitor configuration changed
        if (!ScreensMatchForms())
            RebuildOverlayForms();

        if (_currentSnapshot is null || _currentWallpapers.Count == 0)
        {
            RefreshDesktopSync();
        }
        else
        {
            // Apply latest bounds (in case ShowTaskbar setting changed or taskbar moved)
            foreach (var form in _forms)
                form.UpdateBoundsFromScreen();
        }

        _isVisible = true;
        _suppressAutoHide = true;
        _lastShownUtc = DateTime.UtcNow;

        var cursorScreen = Screen.FromPoint(Cursor.Position);
        var cursorForm = _forms.FirstOrDefault(f =>
            f.ScreenDeviceName.Equals(cursorScreen.DeviceName, StringComparison.OrdinalIgnoreCase));

        DesktopOverlayForm? focusTarget = null;

        if (_settings.ActiveMonitorOnly)
        {
            var targetForm = cursorForm ?? _forms.FirstOrDefault(f => f.IsPrimaryMonitor) ?? _forms.FirstOrDefault();
            foreach (var form in _forms)
            {
                if (ReferenceEquals(form, targetForm))
                {
                    form.ClearSelection();
                    form.Show();
                    form.TopMost = true;
                    focusTarget = form;
                }
                else if (form.Visible)
                {
                    form.Hide();
                }
            }
        }
        else
        {
            DesktopOverlayForm? primaryForm = null;
            foreach (var form in _forms)
            {
                form.ClearSelection();
                form.Show();
                form.TopMost = true;
                if (form.IsPrimaryMonitor)
                    primaryForm = form;
            }

            focusTarget = cursorForm ?? primaryForm ?? _forms.FirstOrDefault();
        }

        if (focusTarget is not null)
        {
            focusTarget.Activate();
            Win32.ForceForegroundWindow(focusTarget.Handle);
            focusTarget.Focus();
        }

        // Release auto-hide suppression shortly after showing so multi-monitor activation settles cleanly
        var settleTimer = new System.Windows.Forms.Timer { Interval = 200 };
        settleTimer.Tick += (_, _) =>
        {
            settleTimer.Stop();
            settleTimer.Dispose();
            _suppressAutoHide = false;
        };
        settleTimer.Start();

        // Always sync latest desktop positions & wallpaper smoothly in background after instant reveal
        RefreshDesktopAsync();
    }

    public void HideOverlay()
    {
        if (!_isVisible) return;

        _isVisible = false;
        _deactivateCheckTimer.Stop();

        foreach (var form in _forms)
        {
            if (form.Visible)
                form.Hide();
        }
    }

    public void LaunchItem(DesktopItem item, bool runAsAdmin, bool keepOverlayOpen)
    {
        bool shouldHide = _settings.HideAfterLaunch && !keepOverlayOpen;

        // Temporarily suppress deactivate race while launching
        _suppressAutoHide = true;
        try
        {
            DesktopReaderService.LaunchItem(item, runAsAdmin);
        }
        finally
        {
            if (shouldHide)
            {
                HideOverlay();
            }
            _suppressAutoHide = false;
        }
    }

    public void NotifyContextMenuOpening()
    {
        _suppressAutoHide = true;
    }

    public void NotifyContextMenuClosed()
    {
        _suppressAutoHide = false;
    }

    public void HandleOverlayDeactivated()
    {
        if (!_isVisible || !_settings.AutoHideOnFocusLoss || _suppressAutoHide)
            return;

        if ((DateTime.UtcNow - _lastShownUtc).TotalMilliseconds < 250)
            return;

        // Defer check briefly so clicking between our own multi-monitor overlay forms doesn't trigger hide
        _deactivateCheckTimer.Stop();
        _deactivateCheckTimer.Start();
    }

    private void CheckAutoHideAfterDeactivate()
    {
        if (!_isVisible || !_settings.AutoHideOnFocusLoss || _suppressAutoHide)
            return;

        if (_forms.Any(f => f.IsContextMenuOpen))
            return;

        IntPtr fg = Win32.GetForegroundWindow();
        bool isOurOverlay = _forms.Any(f => f.Visible && f.Handle == fg);
        if (!isOurOverlay)
        {
            HideOverlay();
        }
    }

    public void ApplySettingsChanged()
    {
        RebuildOverlayForms();
        if (_isVisible)
            RefreshDesktopSync();
        else
            PreloadInBackground();
    }

    public void RefreshDesktopNow()
    {
        RefreshDesktopSync();
    }

    public void ScheduleBackgroundRefresh()
    {
        if (_uiContext is not null)
        {
            _uiContext.Post(_ =>
            {
                _refreshDebounceTimer.Stop();
                _refreshDebounceTimer.Start();
            }, null);
        }
    }

    public void RequestOpenSettings()
    {
        OpenSettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void PreloadInBackground()
    {
        RefreshDesktopAsync();
    }

    private void RefreshDesktopSync()
    {
        var screens = Screen.AllScreens;
        bool coverTaskbar = !_settings.ShowTaskbar;
        var wallpapers = _wallpaperService.RenderWallpapersForScreens(screens, coverTaskbar, _settings.WindowSizePercent);
        var snapshot = _desktopReader.CaptureDesktop();
        ApplyCapturedData(wallpapers, snapshot);
    }

    private void RefreshDesktopAsync()
    {
        if (_isRefreshing) return;
        _isRefreshing = true;

        var screens = Screen.AllScreens;
        bool coverTaskbar = !_settings.ShowTaskbar;
        int sizePercent = _settings.WindowSizePercent;

        Task.Run(() =>
        {
            Dictionary<string, Bitmap>? wallpapers = null;
            DesktopSnapshot? snapshot = null;

            try
            {
                wallpapers = _wallpaperService.RenderWallpapersForScreens(screens, coverTaskbar, sizePercent);
                snapshot = _desktopReader.CaptureDesktop();
            }
            catch
            {
                wallpapers?.Values.ToList().ForEach(b => b.Dispose());
                snapshot?.Dispose();
                wallpapers = null;
                snapshot = null;
            }

            void ApplyOnUi()
            {
                _isRefreshing = false;
                if (wallpapers is not null && snapshot is not null)
                {
                    ApplyCapturedData(wallpapers, snapshot);
                }
            }

            if (_uiContext is not null)
                _uiContext.Post(_ => ApplyOnUi(), null);
            else
                ApplyOnUi();
        });
    }

    private void ApplyCapturedData(Dictionary<string, Bitmap> newWallpapers, DesktopSnapshot newSnapshot)
    {
        var oldWallpapers = _currentWallpapers;
        var oldSnapshot = _currentSnapshot;

        _currentWallpapers = newWallpapers;
        _currentSnapshot = newSnapshot;

        foreach (var form in _forms)
        {
            newWallpapers.TryGetValue(form.ScreenDeviceName, out var wp);

            var monitorBase = form.MonitorBaseArea;
            var monitorItems = newSnapshot.Items
                .Where(item =>
                {
                    var center = new Point(
                        item.ScreenPosition.X + item.CellSize.Width / 2,
                        item.ScreenPosition.Y + item.CellSize.Height / 2);
                    return monitorBase.Contains(center) ||
                           Screen.FromPoint(center).DeviceName.Equals(form.ScreenDeviceName, StringComparison.OrdinalIgnoreCase);
                })
                .ToList();

            form.SetContent(wp, monitorItems);
        }

        foreach (var bmp in oldWallpapers.Values)
            bmp.Dispose();
        oldSnapshot?.Dispose();
    }

    private bool ScreensMatchForms()
    {
        var screens = Screen.AllScreens;
        if (screens.Length != _forms.Count) return false;

        for (int i = 0; i < screens.Length; i++)
        {
            var expected = _forms[i].ComputeExpectedBounds();
            if (!_forms[i].ScreenDeviceName.Equals(screens[i].DeviceName, StringComparison.OrdinalIgnoreCase) ||
                _forms[i].Bounds != expected)
            {
                return false;
            }
        }
        return true;
    }

    private void RebuildOverlayForms()
    {
        bool wasVisible = _isVisible;
        HideOverlay();

        foreach (var form in _forms)
            form.Dispose();
        _forms.Clear();

        foreach (var screen in Screen.AllScreens)
        {
            var form = new DesktopOverlayForm(this, _settings, screen);
            _forms.Add(form);
        }

        if (_currentSnapshot is not null && _currentWallpapers.Count > 0)
        {
            foreach (var form in _forms)
            {
                _currentWallpapers.TryGetValue(form.ScreenDeviceName, out var wp);
                var monitorItems = _currentSnapshot.Items
                    .Where(item =>
                    {
                        var center = new Point(
                            item.ScreenPosition.X + item.CellSize.Width / 2,
                            item.ScreenPosition.Y + item.CellSize.Height / 2);
                        return Screen.FromPoint(center).DeviceName.Equals(form.ScreenDeviceName, StringComparison.OrdinalIgnoreCase);
                    })
                    .ToList();
                form.SetContent(wp, monitorItems);
            }
        }

        if (wasVisible)
            ShowOverlay();
    }

    private void SetupDesktopWatchers()
    {
        void WatchFolder(Environment.SpecialFolder folder)
        {
            try
            {
                var path = Environment.GetFolderPath(folder);
                if (!Directory.Exists(path)) return;

                var watcher = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = false,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                    EnableRaisingEvents = true
                };

                watcher.Created += (_, _) => ScheduleBackgroundRefresh();
                watcher.Deleted += (_, _) => ScheduleBackgroundRefresh();
                watcher.Renamed += (_, _) => ScheduleBackgroundRefresh();
                watcher.Changed += (_, _) => ScheduleBackgroundRefresh();

                _watchers.Add(watcher);
            }
            catch
            {
                // Ignore inaccessible desktop folders
            }
        }

        WatchFolder(Environment.SpecialFolder.DesktopDirectory);
        WatchFolder(Environment.SpecialFolder.CommonDesktopDirectory);
    }

    public void Dispose()
    {
        _refreshDebounceTimer.Dispose();
        _deactivateCheckTimer.Dispose();

        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();

        foreach (var form in _forms)
            form.Dispose();
        _forms.Clear();

        foreach (var bmp in _currentWallpapers.Values)
            bmp.Dispose();
        _currentWallpapers.Clear();

        _currentSnapshot?.Dispose();
        _currentSnapshot = null;
    }
}
