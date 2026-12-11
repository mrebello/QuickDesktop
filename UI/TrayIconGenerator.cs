using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using QuickDesktop.Native;

namespace QuickDesktop.UI;

internal static class TrayIconGenerator
{
    public static Icon CreateAppIcon(bool isPaused = false)
    {
        var baseIcon = LoadEmbeddedAppIcon(SystemInformation.SmallIconSize.Width, SystemInformation.SmallIconSize.Height)
            ?? LoadEmbeddedAppIcon(32, 32)
            ?? ExtractFromExecutable();

        if (baseIcon is not null)
        {
            if (!isPaused)
                return baseIcon;

            try
            {
                return CreatePausedVariant(baseIcon);
            }
            finally
            {
                baseIcon.Dispose();
            }
        }

        return CreateFallbackIcon(isPaused);
    }

    private static Icon? LoadEmbeddedAppIcon(int width, int height)
    {
        try
        {
            IntPtr hModule = Win32.GetModuleHandle(null);
            if (hModule == IntPtr.Zero) return null;

            IntPtr hIcon = Win32.LoadImage(
                hModule,
                Win32.IDI_APPLICATION,
                Win32.IMAGE_ICON,
                Math.Max(16, width),
                Math.Max(16, height),
                Win32.LR_DEFAULTCOLOR);

            if (hIcon == IntPtr.Zero) return null;

            try
            {
                using var temp = Icon.FromHandle(hIcon);
                return (Icon)temp.Clone();
            }
            finally
            {
                Win32.DestroyIcon(hIcon);
            }
        }
        catch
        {
            return null;
        }
    }

    private static Icon? ExtractFromExecutable()
    {
        try
        {
            var exePath = Application.ExecutablePath;
            if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
                return Icon.ExtractAssociatedIcon(exePath);
        }
        catch
        {
            // Ignore
        }
        return null;
    }

    private static Icon CreatePausedVariant(Icon source)
    {
        using var srcBmp = source.ToBitmap();
        int size = Math.Max(16, Math.Max(srcBmp.Width, srcBmp.Height));
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        // Draw desaturated/dimmed copy of the app icon
        var grayMatrix = new ColorMatrix(new[]
        {
            new[] { 0.30f, 0.30f, 0.30f, 0f, 0f },
            new[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
            new[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
            new[] { 0f,    0f,    0f,    0.72f, 0f },
            new[] { 0f,    0f,    0f,    0f, 1f }
        });

        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(grayMatrix);
        g.DrawImage(srcBmp, new Rectangle(0, 0, size, size), 0, 0, srcBmp.Width, srcBmp.Height, GraphicsUnit.Pixel, attrs);

        // Subtle amber pause badge in bottom-right corner
        float badge = Math.Max(7f, size * 0.44f);
        float bx = size - badge;
        float by = size - badge;
        using var badgeBrush = new SolidBrush(Color.FromArgb(245, 224, 148, 24));
        using var badgeBorder = new Pen(Color.FromArgb(230, 40, 40, 45), 1f);
        g.FillEllipse(badgeBrush, bx, by, badge - 0.5f, badge - 0.5f);
        g.DrawEllipse(badgeBorder, bx, by, badge - 0.5f, badge - 0.5f);

        float barW = Math.Max(1.4f, badge * 0.18f);
        float barH = badge * 0.48f;
        float barY = by + (badge - barH) / 2f;
        float gap = Math.Max(1.2f, badge * 0.14f);
        float centerX = bx + badge / 2f;
        using var barBrush = new SolidBrush(Color.FromArgb(255, 30, 30, 35));
        g.FillRectangle(barBrush, centerX - gap / 2f - barW, barY, barW, barH);
        g.FillRectangle(barBrush, centerX + gap / 2f, barY, barW, barH);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }

    private static Icon CreateFallbackIcon(bool isPaused)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        var screenRect = new RectangleF(2, 4, 28, 20);
        Color topColor = isPaused ? Color.FromArgb(120, 125, 135) : Color.FromArgb(0, 120, 212);
        Color bottomColor = isPaused ? Color.FromArgb(80, 85, 95) : Color.FromArgb(0, 78, 152);
        using var bgBrush = new LinearGradientBrush(screenRect, topColor, bottomColor, LinearGradientMode.ForwardDiagonal);
        g.FillRectangle(bgBrush, screenRect);

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            return (Icon)tempIcon.Clone();
        }
        finally
        {
            Win32.DestroyIcon(hIcon);
        }
    }
}
