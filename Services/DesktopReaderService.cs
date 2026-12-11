using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using QuickDesktop.Models;
using QuickDesktop.Native;

namespace QuickDesktop.Services;

internal sealed class DesktopReaderService
{
    private const int SWC_DESKTOP = 8;
    private const int SWFO_NEEDDISPATCH = 1;
    private const uint SVGIO_ALLVIEW = 2;

    private const uint SFGAO_LINK = 0x00010000;
    private const uint SFGAO_FOLDER = 0x20000000;

    public DesktopSnapshot CaptureDesktop()
    {
        DesktopSnapshot? snapshot = null;
        Exception? capturedError = null;

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
        {
            snapshot = CaptureDesktopOnSta();
        }
        else
        {
            var thread = new Thread(() =>
            {
                try
                {
                    snapshot = CaptureDesktopOnSta();
                }
                catch (Exception ex)
                {
                    capturedError = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            thread.Join();

            if (capturedError is not null)
                Debug.WriteLine($"CaptureDesktopOnSta error: {capturedError}");
        }

        return snapshot ?? CaptureFallbackDesktop();
    }

    private DesktopSnapshot? CaptureDesktopOnSta()
    {
        object? shellWindowsObj = null;
        object? desktopDispatch = null;
        object? shellBrowserObj = null;
        IShellView? shellView = null;
        object? desktopFolderObj = null;

        try
        {
            var shellWindowsType = Type.GetTypeFromCLSID(ShellGuids.CLSID_ShellWindows);
            if (shellWindowsType is null)
                return null;

            shellWindowsObj = Activator.CreateInstance(shellWindowsType);
            if (shellWindowsObj is not IShellWindows shellWindows)
                return null;

            object empty1 = 0;
            object empty2 = 0;
            desktopDispatch = shellWindows.FindWindowSW(ref empty1, ref empty2, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH);
            if (desktopDispatch is not Native.IServiceProvider serviceProvider)
                return null;

            var sidTopLevel = ShellGuids.SID_STopLevelBrowser;
            var iidShellBrowser = ShellGuids.IID_IShellBrowser;
            if (serviceProvider.QueryService(ref sidTopLevel, ref iidShellBrowser, out shellBrowserObj) != 0 ||
                shellBrowserObj is not IShellBrowser shellBrowser)
                return null;

            if (shellBrowser.QueryActiveShellView(out shellView) != 0 || shellView is null)
                return null;

            if (shellView is not IFolderView folderView)
                return null;

            shellView.GetWindow(out IntPtr hwndShellView);
            IntPtr hwndListView = hwndShellView != IntPtr.Zero
                ? Win32.FindWindowEx(hwndShellView, IntPtr.Zero, "SysListView32", null)
                : IntPtr.Zero;

            int iconSize = 48;
            if (shellView is IFolderView2 folderView2)
            {
                if (folderView2.GetViewModeAndIconSize(out _, out int reportedSize) == 0 &&
                    reportedSize is >= 16 and <= 256)
                {
                    iconSize = reportedSize;
                }
            }

            var cellSize = GetDesktopCellSize(folderView, hwndListView, iconSize);

            var iidFolder = ShellGuids.IID_IShellFolder;
            if (folderView.GetFolder(ref iidFolder, out desktopFolderObj) != 0 || desktopFolderObj is null)
                return null;

            if (folderView.ItemCount(SVGIO_ALLVIEW, out int count) != 0 || count <= 0)
                return CaptureFallbackDesktop(iconSize, cellSize);

            var snapshot = new DesktopSnapshot
            {
                IconSize = iconSize,
                CellSize = cellSize,
                UsedExactPositions = true
            };

        var iidImageList = ShellGuids.IID_IImageList;
        IImageList? systemImageList = null;
        int shilSize = iconSize <= 32 ? Win32.SHIL_LARGE : (iconSize <= 64 ? Win32.SHIL_EXTRALARGE : Win32.SHIL_JUMBO);
        Win32.SHGetImageList(shilSize, ref iidImageList, out systemImageList);
        if (systemImageList is null)
            Win32.SHGetImageList(Win32.SHIL_EXTRALARGE, ref iidImageList, out systemImageList);

        try
        {
            var iidShellItem = ShellGuids.IID_IShellItem;
            int validPositionCount = 0;

            for (int i = 0; i < count; i++)
            {
                IntPtr itemPidl = IntPtr.Zero;
                object? shellItemObj = null;
                IntPtr fullPidl = IntPtr.Zero;

                try
                {
                    if (folderView.Item(i, out itemPidl) != 0 || itemPidl == IntPtr.Zero)
                        continue;

                    int hrPos = folderView.GetItemPosition(itemPidl, out Win32.POINT pt);
                    bool hasPos = hrPos == 0;
                    if (hasPos)
                    {
                        if (hwndListView != IntPtr.Zero)
                            Win32.ClientToScreen(hwndListView, ref pt);
                        validPositionCount++;
                    }

                    if (Win32.SHCreateItemWithParent(IntPtr.Zero, desktopFolderObj, itemPidl, ref iidShellItem, out shellItemObj) != 0 ||
                        shellItemObj is not IShellItem shellItem)
                        continue;

                    shellItem.GetDisplayName(SIGDN.NORMALDISPLAY, out string? displayName);
                    if (displayName is null || string.IsNullOrWhiteSpace(displayName))
                        continue;

                    string? filePath = null;
                    if (shellItem.GetDisplayName(SIGDN.FILESYSPATH, out string? fsPath) == 0)
                        filePath = fsPath;

                    uint attribs = 0;
                    shellItem.GetAttributes(SFGAO_LINK | SFGAO_FOLDER, out attribs);
                    bool isShortcut = (attribs & SFGAO_LINK) != 0 ||
                        (filePath?.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ?? false) ||
                        (filePath?.EndsWith(".url", StringComparison.OrdinalIgnoreCase) ?? false);
                    bool isFolder = (attribs & SFGAO_FOLDER) != 0;

                    byte[] pidlBytes;
                    if (Win32.SHGetIDListFromObject(shellItem, out fullPidl) == 0 && fullPidl != IntPtr.Zero)
                    {
                        pidlBytes = CopyPidlBytes(fullPidl);
                    }
                    else
                    {
                        pidlBytes = CopyPidlBytes(itemPidl);
                    }

                    if (pidlBytes.Length == 0)
                        continue;

                    IntPtr effectivePidl = fullPidl != IntPtr.Zero ? fullPidl : itemPidl;
                    var iconBmp = ExtractShellIcon(effectivePidl, systemImageList, iconSize);

                    // SysListView32 GetItemPosition returns the upper-left corner of the icon position inside the cell.
                    // Align the cell horizontally around the icon's reported X coordinate (typical padding is ~ (cellW - iconSize) / 2).
                    int cellX = pt.X - Math.Max(0, (cellSize.Width - iconSize) / 2);
                    int cellY = pt.Y;

                    // Guard against negative off-screen shift on the left edge of a monitor
                    var containingScreen = Screen.FromPoint(new Point(pt.X, pt.Y));
                    if (cellX < containingScreen.WorkingArea.Left && pt.X >= containingScreen.WorkingArea.Left)
                        cellX = containingScreen.WorkingArea.Left;

                    snapshot.Items.Add(new DesktopItem
                    {
                        DisplayName = displayName,
                        FilePath = filePath,
                        AbsolutePidl = pidlBytes,
                        ScreenPosition = new Point(cellX, cellY),
                        CellSize = cellSize,
                        IconSize = iconSize,
                        IsShortcut = isShortcut,
                        IsFolder = isFolder,
                        SupportsRunAsAdmin = CanRunAsAdmin(filePath, isShortcut),
                        IconBitmap = iconBmp
                    });
                }
                catch
                {
                    // Skip broken shell item without failing the entire desktop read
                }
                finally
                {
                    if (fullPidl != IntPtr.Zero) Win32.CoTaskMemFree(fullPidl);
                    if (itemPidl != IntPtr.Zero) Win32.CoTaskMemFree(itemPidl);
                    if (shellItemObj is not null) Marshal.ReleaseComObject(shellItemObj);
                }
            }

            if (snapshot.Items.Count == 0)
            {
                snapshot.Dispose();
                return CaptureFallbackDesktop(iconSize, cellSize);
            }

            if (validPositionCount == 0)
            {
                snapshot.UsedExactPositions = false;
                LayoutItemsInGrid(snapshot.Items, cellSize);
            }

            return snapshot;
        }
        finally
        {
            if (systemImageList is not null) Marshal.ReleaseComObject(systemImageList);
        }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (desktopFolderObj is not null) Marshal.ReleaseComObject(desktopFolderObj);
            if (shellView is not null) Marshal.ReleaseComObject(shellView);
            if (shellBrowserObj is not null) Marshal.ReleaseComObject(shellBrowserObj);
            if (desktopDispatch is not null) Marshal.ReleaseComObject(desktopDispatch);
            if (shellWindowsObj is not null) Marshal.ReleaseComObject(shellWindowsObj);
        }
    }

    private static Size GetDesktopCellSize(IFolderView folderView, IntPtr hwndListView, int iconSize)
    {
        int spacingX = 0;
        int spacingY = 0;

        try
        {
            var sp = new Win32.POINT();
            if (folderView.GetSpacing(ref sp) == 0 && sp.X > 0 && sp.Y > 0)
            {
                spacingX = sp.X;
                spacingY = sp.Y;
            }
        }
        catch
        {
            // Ignore
        }

        if ((spacingX <= 0 || spacingY <= 0) && hwndListView != IntPtr.Zero)
        {
            var packed = Win32.SendMessage(hwndListView, Win32.LVM_GETITEMSPACING, IntPtr.Zero, IntPtr.Zero).ToInt64();
            int lx = (int)(packed & 0xFFFF);
            int ly = (int)((packed >> 16) & 0xFFFF);
            if (lx > 0 && ly > 0)
            {
                spacingX = lx;
                spacingY = ly;
            }
        }

        int width = spacingX >= iconSize + 12 ? spacingX : Math.Max(68, iconSize + 32);
        int height = spacingY >= iconSize + 16 ? spacingY : Math.Max(76, iconSize + 44);

        // Clamp to sane bounds without inflating compact Windows desktop grids (e.g. 64x73)
        width = MathCompat.Clamp(width, 48, 240);
        height = MathCompat.Clamp(height, 56, 260);
        return new Size(width, height);
    }

    private DesktopSnapshot CaptureFallbackDesktop(int iconSize = 48, Size? cellSize = null)
    {
        var size = cellSize ?? new Size(Math.Max(84, iconSize + 36), Math.Max(100, iconSize + 52));
        var snapshot = new DesktopSnapshot
        {
            IconSize = iconSize,
            CellSize = size,
            UsedExactPositions = false
        };

        var paths = new List<string>();
        void CollectFolder(Environment.SpecialFolder folder)
        {
            try
            {
                var dir = Environment.GetFolderPath(folder);
                if (!Directory.Exists(dir)) return;

                foreach (var entry in Directory.EnumerateFileSystemEntries(dir))
                {
                    var name = Path.GetFileName(entry);
                    if (name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                        continue;

                    try
                    {
                        var attr = File.GetAttributes(entry);
                        if ((attr & FileAttributes.Hidden) != 0 || (attr & FileAttributes.System) != 0)
                            continue;
                    }
                    catch
                    {
                        continue;
                    }

                    paths.Add(entry);
                }
            }
            catch
            {
                // Ignore inaccessible folder
            }
        }

        CollectFolder(Environment.SpecialFolder.DesktopDirectory);
        CollectFolder(Environment.SpecialFolder.CommonDesktopDirectory);

        var iidImageList = ShellGuids.IID_IImageList;
        Win32.SHGetImageList(iconSize <= 32 ? Win32.SHIL_LARGE : Win32.SHIL_EXTRALARGE, ref iidImageList, out var systemImageList);

        try
        {
            var iidShellItem = ShellGuids.IID_IShellItem;
            foreach (var path in paths.OrderBy(Path.GetFileName, StringComparer.CurrentCultureIgnoreCase))
            {
                object? obj = null;
                IntPtr pidl = IntPtr.Zero;
                try
                {
                    if (Win32.SHCreateItemFromParsingName(path, IntPtr.Zero, ref iidShellItem, out obj) != 0 ||
                        obj is not IShellItem shellItem)
                        continue;

                    shellItem.GetDisplayName(SIGDN.NORMALDISPLAY, out string? displayName);
                    displayName ??= Path.GetFileNameWithoutExtension(path);

                    if (Win32.SHGetIDListFromObject(shellItem, out pidl) != 0 || pidl == IntPtr.Zero)
                        continue;

                    var pidlBytes = CopyPidlBytes(pidl);
                    bool isShortcut = path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ||
                                      path.EndsWith(".url", StringComparison.OrdinalIgnoreCase);
                    bool isFolder = Directory.Exists(path);
                    var bmp = ExtractShellIcon(pidl, systemImageList, iconSize);

                    snapshot.Items.Add(new DesktopItem
                    {
                        DisplayName = displayName,
                        FilePath = path,
                        AbsolutePidl = pidlBytes,
                        CellSize = size,
                        IconSize = iconSize,
                        IsShortcut = isShortcut,
                        IsFolder = isFolder,
                        SupportsRunAsAdmin = CanRunAsAdmin(path, isShortcut),
                        IconBitmap = bmp
                    });
                }
                catch
                {
                    // Skip item
                }
                finally
                {
                    if (pidl != IntPtr.Zero) Win32.CoTaskMemFree(pidl);
                    if (obj is not null) Marshal.ReleaseComObject(obj);
                }
            }
        }
        finally
        {
            if (systemImageList is not null) Marshal.ReleaseComObject(systemImageList);
        }

        LayoutItemsInGrid(snapshot.Items, size);
        return snapshot;
    }

    private static void LayoutItemsInGrid(List<DesktopItem> items, Size cellSize)
    {
        var workArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
        int marginX = 12;
        int marginY = 12;
        int col = 0;
        int row = 0;
        int maxRows = Math.Max(1, (workArea.Height - marginY * 2) / cellSize.Height);

        foreach (var item in items)
        {
            int x = workArea.Left + marginX + col * cellSize.Width;
            int y = workArea.Top + marginY + row * cellSize.Height;
            item.ScreenPosition = new Point(x, y);

            row++;
            if (row >= maxRows)
            {
                row = 0;
                col++;
            }
        }
    }

    private static Bitmap? ExtractShellIcon(IntPtr pidl, IImageList? systemImageList, int iconSize)
    {
        if (pidl == IntPtr.Zero)
            return null;

        // Primary path: Windows System Image List (exact same icons & overlays used by Explorer's Desktop)
        var shfi = new Win32.SHFILEINFO();
        var res = Win32.SHGetFileInfo(
            pidl,
            0,
            ref shfi,
            (uint)Marshal.SizeOf<Win32.SHFILEINFO>(),
            Win32.SHGFI_PIDL | Win32.SHGFI_ICON | Win32.SHGFI_OVERLAYINDEX);

        IntPtr shfiIcon = shfi.hIcon;
        try
        {
            if (res != IntPtr.Zero && systemImageList is not null)
            {
                int iconIndex = shfi.iIcon & 0x00FFFFFF;
                int overlayIndex = (shfi.iIcon >> 24) & 0xFF;
                uint flags = Win32.ILD_TRANSPARENT | ((uint)overlayIndex << 8);

                if (systemImageList.GetIcon(iconIndex, flags, out IntPtr hListIcon) == 0 && hListIcon != IntPtr.Zero)
                {
                    try
                    {
                        using var ico = Icon.FromHandle(hListIcon);
                        return ico.ToBitmap();
                    }
                    finally
                    {
                        Win32.DestroyIcon(hListIcon);
                    }
                }
            }

            // Fallback 1: direct HICON returned by SHGetFileInfo
            if (shfiIcon != IntPtr.Zero)
            {
                using var ico = Icon.FromHandle(shfiIcon);
                return ico.ToBitmap();
            }
        }
        finally
        {
            if (shfiIcon != IntPtr.Zero)
                Win32.DestroyIcon(shfiIcon);
        }

        // Fallback 2: local in-process IShellItemImageFactory from absolute PIDL
        var iidShellItem = ShellGuids.IID_IShellItem;
        object? localItemObj = null;
        try
        {
            if (Win32.SHCreateItemFromIDList(pidl, ref iidShellItem, out localItemObj) == 0 &&
                localItemObj is IShellItemImageFactory imageFactory)
            {
                if (imageFactory.GetImage(
                    new Win32.SIZE(iconSize, iconSize),
                    SIIGBF.ICONONLY | SIIGBF.RESIZETOFIT | SIIGBF.BIGGERSIZEOK,
                    out IntPtr hBitmap) == 0 && hBitmap != IntPtr.Zero)
                {
                    try
                    {
                        return HBitmapToAlphaBitmap(hBitmap);
                    }
                    finally
                    {
                        Win32.DeleteObject(hBitmap);
                    }
                }
            }
        }
        catch
        {
            // Ignore fallback failure
        }
        finally
        {
            if (localItemObj is not null)
                Marshal.ReleaseComObject(localItemObj);
        }

        return null;
    }

    private static Bitmap? HBitmapToAlphaBitmap(IntPtr hBitmap)
    {
        if (Win32.GetObject(hBitmap, Marshal.SizeOf<Win32.BITMAP>(), out var bm) == 0)
            return null;

        int width = bm.bmWidth;
        int height = Math.Abs(bm.bmHeight);
        if (width <= 0 || height <= 0)
            return null;

        var bmi = new Win32.BITMAPINFO
        {
            bmiHeader = new Win32.BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<Win32.BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // Top-down DIB
                biPlanes = 1,
                biBitCount = 32,
                biCompression = Win32.BI_RGB
            }
        };

        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        var bmpData = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        IntPtr hdc = Win32.GetDC(IntPtr.Zero);
        try
        {
            int lines = Win32.GetDIBits(hdc, hBitmap, 0, (uint)height, bmpData.Scan0, ref bmi, Win32.DIB_RGB_COLORS);
            if (lines == 0)
            {
                bitmap.UnlockBits(bmpData);
                bitmap.Dispose();
                return null;
            }
        }
        finally
        {
            if (hdc != IntPtr.Zero) Win32.ReleaseDC(IntPtr.Zero, hdc);
        }

        // Verify alpha channel is actually populated (some legacy icons return all-zero alpha)
        int byteCount = Math.Abs(bmpData.Stride) * height;
        var pixels = new byte[byteCount];
        Marshal.Copy(bmpData.Scan0, pixels, 0, byteCount);

        bool hasAnyAlpha = false;
        bool hasAnyColor = false;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if (pixels[i + 3] != 0)
            {
                hasAnyAlpha = true;
                break;
            }
            if (pixels[i] != 0 || pixels[i + 1] != 0 || pixels[i + 2] != 0)
            {
                hasAnyColor = true;
            }
        }

        bitmap.UnlockBits(bmpData);

        if (!hasAnyAlpha && hasAnyColor)
        {
            bitmap.Dispose();
            return null;
        }

        return bitmap;
    }

    private static byte[] CopyPidlBytes(IntPtr pidl)
    {
        if (pidl == IntPtr.Zero) return [];
        uint size = Win32.ILGetSize(pidl);
        if (size == 0) return [];
        var bytes = new byte[size];
        Marshal.Copy(pidl, bytes, 0, (int)size);
        return bytes;
    }

    private static bool CanRunAsAdmin(string? filePath, bool isShortcut)
    {
        if (filePath is null || string.IsNullOrWhiteSpace(filePath)) return false;
        if (isShortcut && filePath.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return true;

        var ext = (Path.GetExtension(filePath) ?? string.Empty).ToLowerInvariant();
        return ext is ".exe" or ".bat" or ".cmd" or ".msi" or ".msc" or ".ps1";
    }

    public static bool LaunchItem(DesktopItem item, bool runAsAdmin = false)
    {
        Win32.AllowSetForegroundWindow(Win32.ASFW_ANY);

        if (runAsAdmin && !string.IsNullOrWhiteSpace(item.FilePath))
        {
            var adminInfo = new Win32.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<Win32.SHELLEXECUTEINFO>(),
                fMask = 0,
                lpVerb = "runas",
                lpFile = item.FilePath,
                nShow = Win32.SW_SHOWNORMAL
            };
            return Win32.ShellExecuteEx(ref adminInfo);
        }

        if (item.AbsolutePidl.Length > 0)
        {
            IntPtr nativePidl = Marshal.AllocHGlobal(item.AbsolutePidl.Length);
            try
            {
                Marshal.Copy(item.AbsolutePidl, 0, nativePidl, item.AbsolutePidl.Length);
                var sei = new Win32.SHELLEXECUTEINFO
                {
                    cbSize = Marshal.SizeOf<Win32.SHELLEXECUTEINFO>(),
                    fMask = Win32.SEE_MASK_IDLIST,
                    lpIDList = nativePidl,
                    nShow = Win32.SW_SHOWNORMAL
                };
                if (Win32.ShellExecuteEx(ref sei))
                    return true;
            }
            finally
            {
                Marshal.FreeHGlobal(nativePidl);
            }
        }

        if (!string.IsNullOrWhiteSpace(item.FilePath))
        {
            var sei = new Win32.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<Win32.SHELLEXECUTEINFO>(),
                lpFile = item.FilePath,
                nShow = Win32.SW_SHOWNORMAL
            };
            return Win32.ShellExecuteEx(ref sei);
        }

        return false;
    }

    public static void ShowProperties(DesktopItem item)
    {
        if (item.AbsolutePidl.Length == 0) return;

        IntPtr nativePidl = Marshal.AllocHGlobal(item.AbsolutePidl.Length);
        try
        {
            Marshal.Copy(item.AbsolutePidl, 0, nativePidl, item.AbsolutePidl.Length);
            var sei = new Win32.SHELLEXECUTEINFO
            {
                cbSize = Marshal.SizeOf<Win32.SHELLEXECUTEINFO>(),
                fMask = Win32.SEE_MASK_INVOKEIDLIST,
                lpVerb = "properties",
                lpIDList = nativePidl,
                nShow = Win32.SW_SHOWNORMAL
            };
            Win32.ShellExecuteEx(ref sei);
        }
        finally
        {
            Marshal.FreeHGlobal(nativePidl);
        }
    }

    public static void OpenFileLocation(DesktopItem item)
    {
        if (string.IsNullOrWhiteSpace(item.FilePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"/select,\"{item.FilePath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore
        }
    }
}
