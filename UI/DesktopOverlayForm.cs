using System.Drawing.Drawing2D;
using QuickDesktop.Models;
using QuickDesktop.Native;
using QuickDesktop.Services;

namespace QuickDesktop.UI;

internal sealed class DesktopOverlayForm : Form
{
    private readonly OverlayManager _manager;
    private readonly AppSettings _settings;
    private readonly Screen _screen;

    private Bitmap? _wallpaper;
    private List<DesktopItem> _items = [];

    private DesktopItem? _hoveredItem;
    private DesktopItem? _selectedItem;

    private string _typeAheadBuffer = string.Empty;
    private DateTime _lastTypeAheadUtc = DateTime.MinValue;

    private Font _labelFont;
    private ContextMenuStrip? _activeMenu;

    public string ScreenDeviceName => _screen.DeviceName;
    public bool IsPrimaryMonitor => _screen.Primary;
    public bool IsContextMenuOpen => _activeMenu is { Visible: true };
    public Rectangle MonitorBaseArea => _settings.ShowTaskbar ? _screen.WorkingArea : _screen.Bounds;

    private float ScaleX => MonitorBaseArea.Width > 0 ? (float)ClientSize.Width / MonitorBaseArea.Width : 1f;
    private float ScaleY => MonitorBaseArea.Height > 0 ? (float)ClientSize.Height / MonitorBaseArea.Height : 1f;
    private float UniformScale => Math.Min(ScaleX, ScaleY);

    public DesktopOverlayForm(OverlayManager manager, AppSettings settings, Screen screen)
    {
        _manager = manager;
        _settings = settings;
        _screen = screen;

        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        BackColor = Color.Black;
        Cursor = Cursors.Default;

        SetStyle(
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.UserPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.Opaque,
            true);

        _labelFont = CreateDesktopLabelFont(1f);
        UpdateBoundsFromScreen();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= Win32.WS_EX_TOOLWINDOW | Win32.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyWindowCornerPreference();
    }

    private void ApplyWindowCornerPreference()
    {
        if (!IsHandleCreated) return;
        int pref = _settings.WindowSizePercent < 100
            ? Win32.DWMWCP_ROUND
            : Win32.DWMWCP_DONOTROUND;
        Win32.DwmSetWindowAttribute(Handle, Win32.DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RefreshLabelFont();
        Invalidate();
    }

    private void RefreshLabelFont()
    {
        _labelFont.Dispose();
        _labelFont = CreateDesktopLabelFont(UniformScale);
    }

    private static Font CreateDesktopLabelFont(float scale)
    {
        float ptSize = MathCompat.Clamp(9f * scale, 6.5f, 9f);
        return new Font("Segoe UI", ptSize, FontStyle.Regular, GraphicsUnit.Point);
    }

    public Rectangle ComputeExpectedBounds()
    {
        var baseArea = MonitorBaseArea;
        int percent = MathCompat.Clamp(_settings.WindowSizePercent, 40, 100);
        if (percent >= 100)
            return baseArea;

        int width = Math.Max(320, (int)Math.Round(baseArea.Width * (percent / 100.0)));
        int height = Math.Max(240, (int)Math.Round(baseArea.Height * (percent / 100.0)));
        int x = baseArea.X + (baseArea.Width - width) / 2;
        int y = baseArea.Y + (baseArea.Height - height) / 2;
        return new Rectangle(x, y, width, height);
    }

    public void UpdateBoundsFromScreen()
    {
        Bounds = ComputeExpectedBounds();
        ApplyWindowCornerPreference();
        RefreshLabelFont();
    }

    public void SetContent(Bitmap? wallpaper, List<DesktopItem> monitorItems)
    {
        _wallpaper = wallpaper;
        _items = monitorItems;
        _hoveredItem = null;

        if (_selectedItem is not null)
        {
            _selectedItem = _items.FirstOrDefault(i =>
                string.Equals(i.DisplayName, _selectedItem.DisplayName, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(i.FilePath, _selectedItem.FilePath, StringComparison.OrdinalIgnoreCase));
        }

        Invalidate();
    }

    public void ClearSelection()
    {
        if (_selectedItem is not null || _hoveredItem is not null)
        {
            _selectedItem = null;
            _hoveredItem = null;
            Invalidate();
        }
    }

    private Rectangle GetLocalCellRect(DesktopItem item)
    {
        var baseArea = MonitorBaseArea;
        if (_settings.WindowSizePercent >= 100)
        {
            return new Rectangle(
                item.ScreenPosition.X - baseArea.X,
                item.ScreenPosition.Y - baseArea.Y,
                item.CellSize.Width,
                item.CellSize.Height);
        }

        float sx = ScaleX;
        float sy = ScaleY;
        return new Rectangle(
            (int)Math.Round((item.ScreenPosition.X - baseArea.X) * sx),
            (int)Math.Round((item.ScreenPosition.Y - baseArea.Y) * sy),
            Math.Max(24, (int)Math.Round(item.CellSize.Width * sx)),
            Math.Max(32, (int)Math.Round(item.CellSize.Height * sy)));
    }

    private DesktopItem? HitTestItem(Point localPoint)
    {
        // Reverse order so top-most drawn item wins if cells slightly overlap
        for (int i = _items.Count - 1; i >= 0; i--)
        {
            var item = _items[i];
            if (GetLocalCellRect(item).Contains(localPoint))
                return item;
        }
        return null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;

        if (_wallpaper is not null)
        {
            if (_wallpaper.Width == ClientSize.Width && _wallpaper.Height == ClientSize.Height)
            {
                g.DrawImageUnscaled(_wallpaper, 0, 0);
            }
            else
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(_wallpaper, ClientRectangle);
            }
        }
        else
        {
            using var fallbackBrush = new SolidBrush(Color.FromArgb(16, 28, 46));
            g.FillRectangle(fallbackBrush, ClientRectangle);
        }

        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;

        foreach (var item in _items)
        {
            var cell = GetLocalCellRect(item);
            if (!e.ClipRectangle.IntersectsWith(Rectangle.Inflate(cell, 4, 24)))
                continue;

            bool isSelected = ReferenceEquals(item, _selectedItem);
            bool isHovered = ReferenceEquals(item, _hoveredItem);

            DrawDesktopItem(g, item, cell, isSelected, isHovered);
        }

        if (_settings.WindowSizePercent < 100)
        {
            using var framePen = new Pen(Color.FromArgb(115, 255, 255, 255), 1f);
            g.DrawRectangle(framePen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }
    }

    private void DrawDesktopItem(Graphics g, DesktopItem item, Rectangle cell, bool isSelected, bool isHovered)
    {
        // Draw Windows 11 translucent rounded highlight box
        if (isSelected || isHovered)
        {
            var highlightRect = new RectangleF(cell.X + 2, cell.Y + 2, cell.Width - 4, cell.Height - 4);
            using var path = CreateRoundedRect(highlightRect, 5f);

            Color fillColor;
            Color borderColor;
            if (isSelected && isHovered)
            {
                fillColor = Color.FromArgb(92, 165, 215, 255);
                borderColor = Color.FromArgb(185, 215, 240, 255);
            }
            else if (isSelected)
            {
                fillColor = Color.FromArgb(72, 145, 200, 255);
                borderColor = Color.FromArgb(155, 195, 230, 255);
            }
            else
            {
                fillColor = Color.FromArgb(46, 255, 255, 255);
                borderColor = Color.FromArgb(95, 255, 255, 255);
            }

            using var fillBrush = new SolidBrush(fillColor);
            using var borderPen = new Pen(borderColor, 1f);
            g.FillPath(fillBrush, path);
            g.DrawPath(borderPen, path);
        }

        // Draw icon centered horizontally near top of cell
        float scale = UniformScale;
        int iconSize = Math.Max(16, (int)Math.Round(item.IconSize * scale));
        int extraHeight = cell.Height - iconSize;
        int topPad = extraHeight < 42 ? Math.Max(1, (int)Math.Round(2 * scale)) : Math.Max(2, (int)Math.Round(6 * scale));
        int labelGap = extraHeight < 42 ? Math.Max(1, (int)Math.Round(2 * scale)) : Math.Max(2, (int)Math.Round(4 * scale));
        int iconX = cell.X + (cell.Width - iconSize) / 2;
        int iconY = cell.Y + topPad;

        if (item.IconBitmap is not null)
        {
            g.DrawImage(item.IconBitmap, iconX, iconY, iconSize, iconSize);
        }

        // Draw Windows-style label with soft drop shadow below icon
        int labelTop = iconY + iconSize + labelGap;
        int labelHeight = Math.Max(20, cell.Bottom - labelTop - 1);
        var textRect = new Rectangle(cell.X + 2, labelTop, Math.Max(16, cell.Width - 4), labelHeight);

        var flags = TextFormatFlags.HorizontalCenter |
                    TextFormatFlags.Top |
                    TextFormatFlags.WordBreak |
                    TextFormatFlags.EndEllipsis |
                    TextFormatFlags.NoPrefix |
                    TextFormatFlags.NoPadding;

        // Soft shadow pass
        var shadowRect1 = new Rectangle(textRect.X + 1, textRect.Y + 1, textRect.Width, textRect.Height);
        var shadowRect2 = new Rectangle(textRect.X, textRect.Y + 1, textRect.Width, textRect.Height);
        var shadowRect3 = new Rectangle(textRect.X + 1, textRect.Y + 2, textRect.Width, textRect.Height);

        TextRenderer.DrawText(g, item.DisplayName, _labelFont, shadowRect3, Color.FromArgb(120, 0, 0, 0), flags);
        TextRenderer.DrawText(g, item.DisplayName, _labelFont, shadowRect2, Color.FromArgb(145, 0, 0, 0), flags);
        TextRenderer.DrawText(g, item.DisplayName, _labelFont, shadowRect1, Color.FromArgb(200, 0, 0, 0), flags);

        // Crisp white foreground label
        TextRenderer.DrawText(g, item.DisplayName, _labelFont, textRect, Color.White, flags);
    }

    private static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var hit = HitTestItem(e.Location);
        if (!ReferenceEquals(hit, _hoveredItem))
        {
            var prev = _hoveredItem;
            _hoveredItem = hit;

            if (prev is not null) Invalidate(Rectangle.Inflate(GetLocalCellRect(prev), 4, 4));
            if (hit is not null) Invalidate(Rectangle.Inflate(GetLocalCellRect(hit), 4, 4));

            Cursor = (_settings.SingleClickToOpen && hit is not null) ? Cursors.Hand : Cursors.Default;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoveredItem is not null)
        {
            var prev = _hoveredItem;
            _hoveredItem = null;
            Invalidate(Rectangle.Inflate(GetLocalCellRect(prev), 4, 4));
            Cursor = Cursors.Default;
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var hit = HitTestItem(e.Location);

        if (e.Button == MouseButtons.Left)
        {
            SelectItem(hit);

            if (hit is not null && _settings.SingleClickToOpen)
            {
                bool keepOpen = (ModifierKeys & Keys.Control) != 0;
                _manager.LaunchItem(hit, runAsAdmin: false, keepOverlayOpen: keepOpen);
            }
        }
        else if (e.Button == MouseButtons.Right)
        {
            SelectItem(hit);
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left || _settings.SingleClickToOpen)
            return;

        var hit = HitTestItem(e.Location);
        if (hit is not null)
        {
            bool keepOpen = (ModifierKeys & Keys.Control) != 0;
            _manager.LaunchItem(hit, runAsAdmin: false, keepOverlayOpen: keepOpen);
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.Button != MouseButtons.Right) return;

        var hit = HitTestItem(e.Location);
        ShowContextMenu(hit, e.Location);
    }

    private void ShowContextMenu(DesktopItem? item, Point localLocation)
    {
        _activeMenu?.Dispose();
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        if (item is not null)
        {
            var openItem = new ToolStripMenuItem("Abrir") { Font = new Font(menu.Font, FontStyle.Bold) };
            openItem.Click += (_, _) => _manager.LaunchItem(item, runAsAdmin: false, keepOverlayOpen: false);
            menu.Items.Add(openItem);

            var openKeepItem = new ToolStripMenuItem("Abrir e manter desktop visível");
            openKeepItem.Click += (_, _) => _manager.LaunchItem(item, runAsAdmin: false, keepOverlayOpen: true);
            menu.Items.Add(openKeepItem);

            if (item.SupportsRunAsAdmin)
            {
                var adminItem = new ToolStripMenuItem("Executar como administrador");
                adminItem.Click += (_, _) => _manager.LaunchItem(item, runAsAdmin: true, keepOverlayOpen: false);
                menu.Items.Add(adminItem);
            }

            if (!string.IsNullOrWhiteSpace(item.FilePath))
            {
                menu.Items.Add(new ToolStripSeparator());
                var locItem = new ToolStripMenuItem("Abrir local do arquivo");
                locItem.Click += (_, _) =>
                {
                    DesktopReaderService.OpenFileLocation(item);
                    if (_settings.HideAfterLaunch)
                        _manager.HideOverlay();
                };
                menu.Items.Add(locItem);
            }

            menu.Items.Add(new ToolStripSeparator());
            var propItem = new ToolStripMenuItem("Propriedades");
            propItem.Click += (_, _) =>
            {
                DesktopReaderService.ShowProperties(item);
                if (_settings.HideAfterLaunch)
                    _manager.HideOverlay();
            };
            menu.Items.Add(propItem);
        }
        else
        {
            var refreshItem = new ToolStripMenuItem("Atualizar ícones e papel de parede (F5)");
            refreshItem.Click += (_, _) => _manager.RefreshDesktopNow();
            menu.Items.Add(refreshItem);

            var hideItem = new ToolStripMenuItem($"Fechar visualização ({_settings.GetHotkeyDisplayText()} / Esc)");
            hideItem.Click += (_, _) => _manager.HideOverlay();
            menu.Items.Add(hideItem);

            menu.Items.Add(new ToolStripSeparator());

            var settingsItem = new ToolStripMenuItem("Configurações do QuickDesktop...");
            settingsItem.Click += (_, _) =>
            {
                _manager.HideOverlay();
                _manager.RequestOpenSettings();
            };
            menu.Items.Add(settingsItem);
        }

        menu.Closed += (_, _) => _manager.NotifyContextMenuClosed();
        _activeMenu = menu;
        _manager.NotifyContextMenuOpening();
        menu.Show(this, localLocation);
    }

    private void SelectItem(DesktopItem? item)
    {
        if (ReferenceEquals(_selectedItem, item)) return;

        var prev = _selectedItem;
        _selectedItem = item;

        if (prev is not null) Invalidate(Rectangle.Inflate(GetLocalCellRect(prev), 4, 4));
        if (item is not null) Invalidate(Rectangle.Inflate(GetLocalCellRect(item), 4, 4));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        switch (e.KeyCode)
        {
            case Keys.Escape:
                e.Handled = true;
                _manager.HideOverlay();
                break;

            case Keys.Enter:
                if (_selectedItem is not null)
                {
                    e.Handled = true;
                    bool keepOpen = (ModifierKeys & Keys.Control) != 0;
                    _manager.LaunchItem(_selectedItem, runAsAdmin: false, keepOverlayOpen: keepOpen);
                }
                break;

            case Keys.F5:
                e.Handled = true;
                _manager.RefreshDesktopNow();
                break;

            case Keys.Up:
            case Keys.Down:
            case Keys.Left:
            case Keys.Right:
                e.Handled = true;
                MoveSelection(e.KeyCode);
                break;
        }
    }

    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if (char.IsControl(e.KeyChar) || _items.Count == 0)
            return;

        var now = DateTime.UtcNow;
        if ((now - _lastTypeAheadUtc).TotalMilliseconds > 900)
            _typeAheadBuffer = string.Empty;

        _lastTypeAheadUtc = now;
        _typeAheadBuffer += e.KeyChar;

        var match = _items.FirstOrDefault(i =>
            i.DisplayName.StartsWith(_typeAheadBuffer, StringComparison.CurrentCultureIgnoreCase));

        if (match is null && _typeAheadBuffer.Length > 1)
        {
            _typeAheadBuffer = e.KeyChar.ToString();
            match = _items.FirstOrDefault(i =>
                i.DisplayName.StartsWith(_typeAheadBuffer, StringComparison.CurrentCultureIgnoreCase));
        }

        if (match is not null)
            SelectItem(match);
    }

    private void MoveSelection(Keys direction)
    {
        if (_items.Count == 0) return;

        if (_selectedItem is null)
        {
            var first = _items
                .OrderBy(i => i.ScreenPosition.X)
                .ThenBy(i => i.ScreenPosition.Y)
                .First();
            SelectItem(first);
            return;
        }

        var origin = new Point(
            _selectedItem.ScreenPosition.X + _selectedItem.CellSize.Width / 2,
            _selectedItem.ScreenPosition.Y + _selectedItem.CellSize.Height / 2);

        DesktopItem? best = null;
        double bestScore = double.MaxValue;

        foreach (var candidate in _items)
        {
            if (ReferenceEquals(candidate, _selectedItem)) continue;

            int cx = candidate.ScreenPosition.X + candidate.CellSize.Width / 2;
            int cy = candidate.ScreenPosition.Y + candidate.CellSize.Height / 2;
            int dx = cx - origin.X;
            int dy = cy - origin.Y;

            bool valid = direction switch
            {
                Keys.Up => dy < -10,
                Keys.Down => dy > 10,
                Keys.Left => dx < -10,
                Keys.Right => dx > 10,
                _ => false
            };

            if (!valid) continue;

            // Strongly prefer alignment along the movement axis
            double primary = direction is Keys.Up or Keys.Down ? Math.Abs(dy) : Math.Abs(dx);
            double secondary = direction is Keys.Up or Keys.Down ? Math.Abs(dx) : Math.Abs(dy);
            double score = primary + secondary * 2.5;

            if (score < bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (best is not null)
            SelectItem(best);
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        _manager.HandleOverlayDeactivated();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Win32.WM_SETTINGCHANGE || m.Msg == Win32.WM_DISPLAYCHANGE)
        {
            _manager.ScheduleBackgroundRefresh();
        }
        base.WndProc(ref m);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _activeMenu?.Dispose();
            _labelFont.Dispose();
        }
        base.Dispose(disposing);
    }
}
