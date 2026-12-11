using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using QuickDesktop.Native;

namespace QuickDesktop.Services;

internal sealed class WallpaperService
{
    public sealed class MonitorWallpaperInfo
    {
        public string? ImagePath { get; set; }
        public DesktopWallpaperPosition Position { get; set; } = DesktopWallpaperPosition.Fill;
        public Color BackgroundColor { get; set; } = Color.FromArgb(0, 120, 215);
    }

    public Dictionary<string, Bitmap> RenderWallpapersForScreens(Screen[] screens, bool coverTaskbar, int windowSizePercent = 100)
    {
        var result = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        var monitorInfos = new Dictionary<string, MonitorWallpaperInfo>(StringComparer.OrdinalIgnoreCase);
        var defaultColor = Color.FromArgb(16, 24, 38);
        var position = DesktopWallpaperPosition.Fill;
        string? fallbackPath = null;

        try
        {
            var wallpaperType = Type.GetTypeFromCLSID(ShellGuids.CLSID_DesktopWallpaper);
            if (wallpaperType is not null)
            {
                var comObj = Activator.CreateInstance(wallpaperType);
                if (comObj is IDesktopWallpaper dw)
                {
                    try
                    {
                        if (dw.GetBackgroundColor(out uint colorRef) == 0)
                            defaultColor = ColorTranslator.FromWin32((int)colorRef);

                        if (dw.GetPosition(out var pos) == 0)
                            position = pos;

                        if (dw.GetMonitorDevicePathCount(out uint count) == 0)
                        {
                            for (uint i = 0; i < count; i++)
                            {
                                if (dw.GetMonitorDevicePathAt(i, out var monitorId) != 0 || monitorId is null || monitorId.Length == 0)
                                    continue;

                                if (dw.GetMonitorRECT(monitorId, out var rect) != 0)
                                    continue;

                                var monRect = rect.ToRectangle();
                                dw.GetWallpaper(monitorId, out var wpPath);

                                if (string.IsNullOrWhiteSpace(fallbackPath) && !string.IsNullOrWhiteSpace(wpPath))
                                    fallbackPath = wpPath;

                                var matchedScreen = screens.FirstOrDefault(s => s.Bounds == monRect)
                                    ?? screens.FirstOrDefault(s => s.Bounds.IntersectsWith(monRect));

                                if (matchedScreen is not null)
                                {
                                    monitorInfos[matchedScreen.DeviceName] = new MonitorWallpaperInfo
                                    {
                                        ImagePath = wpPath,
                                        Position = position,
                                        BackgroundColor = defaultColor
                                    };
                                }
                            }
                        }
                    }
                    finally
                    {
                        Marshal.FinalReleaseComObject(dw);
                    }
                }
            }
        }
        catch
        {
            // Fallback below
        }

        if (string.IsNullOrWhiteSpace(fallbackPath))
            fallbackPath = GetFallbackWallpaperPath();

        // Compute virtual screen bounds for Span mode
        var virtualBounds = SystemInformation.VirtualScreen;

        // Cache loaded source images by path so multi-monitor shared wallpapers load only once
        var imageCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var screen in screens)
            {
                if (!monitorInfos.TryGetValue(screen.DeviceName, out var info))
                {
                    info = new MonitorWallpaperInfo
                    {
                        ImagePath = fallbackPath,
                        Position = position,
                        BackgroundColor = defaultColor
                    };
                }

                var targetArea = coverTaskbar ? screen.Bounds : screen.WorkingArea;
                Image? srcImage = null;

                var pathToLoad = info.ImagePath;
                if (string.IsNullOrWhiteSpace(pathToLoad) || !File.Exists(pathToLoad))
                    pathToLoad = GetTranscodedWallpaperPathIfExists();

                if (pathToLoad is not null && !string.IsNullOrWhiteSpace(pathToLoad) && File.Exists(pathToLoad))
                {
                    if (!imageCache.TryGetValue(pathToLoad, out srcImage))
                    {
                        srcImage = LoadImageWithoutLock(pathToLoad);
                        if (srcImage is not null)
                            imageCache[pathToLoad] = srcImage;
                    }
                }

                var rendered = RenderForMonitor(srcImage, screen.Bounds, targetArea, virtualBounds, info.Position, info.BackgroundColor, windowSizePercent);
                result[screen.DeviceName] = rendered;
            }
        }
        finally
        {
            foreach (var img in imageCache.Values)
                img.Dispose();
        }

        return result;
    }

    private static Bitmap RenderForMonitor(
        Image? srcImage,
        Rectangle fullMonitorBounds,
        Rectangle visibleTargetArea,
        Rectangle virtualBounds,
        DesktopWallpaperPosition position,
        Color backgroundColor,
        int windowSizePercent)
    {
        int percent = MathCompat.Clamp(windowSizePercent, 40, 100);
        int baseWidth = Math.Max(1, visibleTargetArea.Width);
        int baseHeight = Math.Max(1, visibleTargetArea.Height);
        int width = percent >= 100 ? baseWidth : Math.Max(320, (int)Math.Round(baseWidth * (percent / 100.0)));
        int height = percent >= 100 ? baseHeight : Math.Max(240, (int)Math.Round(baseHeight * (percent / 100.0)));

        var bmp = new Bitmap(width, height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);

        using var g = Graphics.FromImage(bmp);
        g.Clear(backgroundColor);

        if (srcImage is null)
            return bmp;

        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.CompositingQuality = CompositingQuality.HighQuality;

        if (percent < 100)
            g.ScaleTransform((float)width / baseWidth, (float)height / baseHeight);

        // Offset so coordinates are in fullMonitorBounds space, ensuring zero shift when taskbar is excluded
        float offsetX = fullMonitorBounds.X - visibleTargetArea.X;
        float offsetY = fullMonitorBounds.Y - visibleTargetArea.Y;

        int monW = fullMonitorBounds.Width;
        int monH = fullMonitorBounds.Height;
        int imgW = srcImage.Width;
        int imgH = srcImage.Height;

        if (imgW <= 0 || imgH <= 0)
            return bmp;

        switch (position)
        {
            case DesktopWallpaperPosition.Fill:
            {
                float scale = Math.Max((float)monW / imgW, (float)monH / imgH);
                float drawW = imgW * scale;
                float drawH = imgH * scale;
                float x = offsetX + (monW - drawW) / 2f;
                float y = offsetY + (monH - drawH) / 2f;
                g.DrawImage(srcImage, x, y, drawW, drawH);
                break;
            }
            case DesktopWallpaperPosition.Fit:
            {
                float scale = Math.Min((float)monW / imgW, (float)monH / imgH);
                float drawW = imgW * scale;
                float drawH = imgH * scale;
                float x = offsetX + (monW - drawW) / 2f;
                float y = offsetY + (monH - drawH) / 2f;
                g.DrawImage(srcImage, x, y, drawW, drawH);
                break;
            }
            case DesktopWallpaperPosition.Stretch:
            {
                g.DrawImage(srcImage, offsetX, offsetY, monW, monH);
                break;
            }
            case DesktopWallpaperPosition.Center:
            {
                float x = offsetX + (monW - imgW) / 2f;
                float y = offsetY + (monH - imgH) / 2f;
                g.DrawImage(srcImage, x, y, imgW, imgH);
                break;
            }
            case DesktopWallpaperPosition.Tile:
            {
                using var brush = new TextureBrush(srcImage, WrapMode.Tile);
                brush.TranslateTransform(offsetX, offsetY);
                g.FillRectangle(brush, 0, 0, baseWidth, baseHeight);
                break;
            }
            case DesktopWallpaperPosition.Span:
            {
                float scale = Math.Max((float)virtualBounds.Width / imgW, (float)virtualBounds.Height / imgH);
                float drawW = imgW * scale;
                float drawH = imgH * scale;
                float spanX = virtualBounds.X + (virtualBounds.Width - drawW) / 2f - visibleTargetArea.X;
                float spanY = virtualBounds.Y + (virtualBounds.Height - drawH) / 2f - visibleTargetArea.Y;
                g.DrawImage(srcImage, spanX, spanY, drawW, drawH);
                break;
            }
            default:
            {
                g.DrawImage(srcImage, offsetX, offsetY, monW, monH);
                break;
            }
        }

        return bmp;
    }

    private static string? GetFallbackWallpaperPath()
    {
        try
        {
            var buffer = new char[260];
            if (Win32.SystemParametersInfo(Win32.SPI_GETDESKWALLPAPER, (uint)buffer.Length, buffer, 0))
            {
                var path = new string(buffer).TrimEnd('\0');
                if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                    return path;
            }
        }
        catch
        {
            // Ignore
        }

        return GetTranscodedWallpaperPathIfExists();
    }

    private static string? GetTranscodedWallpaperPathIfExists()
    {
        try
        {
            var transcoded = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Microsoft", "Windows", "Themes", "TranscodedWallpaper");
            if (File.Exists(transcoded))
                return transcoded;
        }
        catch
        {
            // Ignore
        }

        return null;
    }

    private static Image? LoadImageWithoutLock(string path)
    {
        try
        {
            var bytes = File.ReadAllBytes(path);
            var ms = new MemoryStream(bytes);
            using var temp = Image.FromStream(ms, useEmbeddedColorManagement: false, validateImageData: false);
            return new Bitmap(temp);
        }
        catch
        {
            return null;
        }
    }
}
