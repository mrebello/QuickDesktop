namespace QuickDesktop.Models;

public sealed class DesktopItem : IDisposable
{
    public string DisplayName { get; set; } = string.Empty;
    public string? FilePath { get; set; }
    public byte[] AbsolutePidl { get; set; } = [];
    public Point ScreenPosition { get; set; }
    public Size CellSize { get; set; }
    public int IconSize { get; set; }
    public bool IsShortcut { get; set; }
    public bool IsFolder { get; set; }
    public bool SupportsRunAsAdmin { get; set; }
    public Bitmap? IconBitmap { get; set; }

    public Rectangle GetScreenCellRect() => new(ScreenPosition, CellSize);

    public void Dispose()
    {
        IconBitmap?.Dispose();
        IconBitmap = null;
    }
}

public sealed class DesktopSnapshot : IDisposable
{
    public List<DesktopItem> Items { get; } = [];
    public Size CellSize { get; set; } = new(76, 98);
    public int IconSize { get; set; } = 48;
    public bool UsedExactPositions { get; set; }

    public void Dispose()
    {
        foreach (var item in Items)
            item.Dispose();
        Items.Clear();
    }
}
