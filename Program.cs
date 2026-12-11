using System.Text;
using QuickDesktop.Services;

namespace QuickDesktop;

internal static class Program
{
    private const string SingleInstanceMutexName = @"Local\QuickDesktop_SingleInstance_Mutex_v1";

    [STAThread]
    private static void Main(string[] args)
    {
        InitializeWinForms();

        if (args.Length >= 2 && args[0].Equals("--diagnostics", StringComparison.OrdinalIgnoreCase))
        {
            RunDiagnostics(args[1]);
            return;
        }

        using var mutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
            return;

        Application.Run(new AppContext());
    }

    private static void InitializeWinForms()
    {
#if NET6_0_OR_GREATER
        ApplicationConfiguration.Initialize();
#else
        try
        {
            Native.Win32.SetProcessDpiAwarenessContext(Native.Win32.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        }
        catch
        {
            // Fallback on older Windows versions
        }
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
#endif
    }

    private static void RunDiagnostics(string outputPath)
    {
        var sb = new StringBuilder();
        var screens = Screen.AllScreens;
        sb.AppendLine($"Screens: {screens.Length}");
        foreach (var s in screens)
            sb.AppendLine($"  {s.DeviceName} Primary={s.Primary} Bounds={s.Bounds} WorkingArea={s.WorkingArea}");

        var wpService = new WallpaperService();
        var wallpapers = wpService.RenderWallpapersForScreens(screens, coverTaskbar: false);
        sb.AppendLine($"Wallpapers rendered: {wallpapers.Count}");
        foreach (var kv in wallpapers)
        {
            var bmp = kv.Value;
            var sample1 = bmp.GetPixel(bmp.Width / 4, bmp.Height / 4);
            var sample2 = bmp.GetPixel(bmp.Width * 3 / 4, bmp.Height * 3 / 4);
            sb.AppendLine($"  {kv.Key}: {bmp.Width}x{bmp.Height}, samples=({sample1.R},{sample1.G},{sample1.B}) ({sample2.R},{sample2.G},{sample2.B})");
            bmp.Dispose();
        }

        var reader = new DesktopReaderService();
        using var snapshot = reader.CaptureDesktop();
        sb.AppendLine($"Desktop snapshot: UsedExactPositions={snapshot.UsedExactPositions}, IconSize={snapshot.IconSize}, CellSize={snapshot.CellSize}, ItemCount={snapshot.Items.Count}");
        int withIcons = snapshot.Items.Count(i => i.IconBitmap is not null);
        sb.AppendLine($"  Items with valid icons: {withIcons}/{snapshot.Items.Count}");
        foreach (var item in snapshot.Items)
        {
            string iconDesc = "null";
            if (item.IconBitmap is not null)
            {
                int opaque = 0;
                int semi = 0;
                int total = item.IconBitmap.Width * item.IconBitmap.Height;
                for (int y = 0; y < item.IconBitmap.Height; y++)
                {
                    for (int x = 0; x < item.IconBitmap.Width; x++)
                    {
                        byte a = item.IconBitmap.GetPixel(x, y).A;
                        if (a == 255) opaque++;
                        else if (a > 0) semi++;
                    }
                }
                iconDesc = $"{item.IconBitmap.Width}x{item.IconBitmap.Height} opaque={opaque * 100 / Math.Max(1, total)}% semi={semi * 100 / Math.Max(1, total)}%";
            }
            sb.AppendLine($"  - [{item.ScreenPosition.X,4},{item.ScreenPosition.Y,4}] '{item.DisplayName}' path='{item.FilePath}' shortcut={item.IsShortcut} icon={iconDesc}");
        }

        // Render contact sheet PNG right beside outputPath for visual inspection
        string sheetPath = Path.ChangeExtension(outputPath, ".png");
        int cols = 10;
        int rows = (snapshot.Items.Count + cols - 1) / cols;
        int tileW = 96;
        int tileH = 92;
        using (var sheet = new Bitmap(cols * tileW, Math.Max(1, rows) * tileH))
        using (var g = Graphics.FromImage(sheet))
        using (var font = new Font("Segoe UI", 8f))
        {
            g.Clear(Color.FromArgb(1, 15, 3));
            for (int i = 0; i < snapshot.Items.Count; i++)
            {
                var item = snapshot.Items[i];
                int cx = (i % cols) * tileW;
                int cy = (i / cols) * tileH;
                g.DrawRectangle(Pens.DarkSlateGray, cx, cy, tileW - 1, tileH - 1);
                if (item.IconBitmap is not null)
                {
                    g.DrawImage(item.IconBitmap, cx + (tileW - snapshot.IconSize) / 2, cy + 6, snapshot.IconSize, snapshot.IconSize);
                }
                TextRenderer.DrawText(g, item.DisplayName, font, new Rectangle(cx + 2, cy + 6 + snapshot.IconSize + 4, tileW - 4, 38), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            sheet.Save(sheetPath, System.Drawing.Imaging.ImageFormat.Png);
        }

        // Also capture SettingsForm layout to verify nothing overflows
        string settingsPng = Path.Combine(Path.GetDirectoryName(outputPath) ?? ".", "settings_preview.png");
        using (var hk = new HotkeyService())
        using (var sf = new UI.SettingsForm(Models.AppSettings.Load(), hk))
        {
            sf.StartPosition = FormStartPosition.Manual;
            sf.Location = new Point(-3000, -3000);
            sf.Show();
            Application.DoEvents();
            using var bmp = new Bitmap(sf.Width, sf.Height);
            sf.DrawToBitmap(bmp, new Rectangle(0, 0, sf.Width, sf.Height));
            bmp.Save(settingsPng, System.Drawing.Imaging.ImageFormat.Png);
            sb.AppendLine($"SettingsForm size: {sf.Width}x{sf.Height} (ClientSize={sf.ClientSize.Width}x{sf.ClientSize.Height})");
            sf.Close();
        }

        File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
    }
}
