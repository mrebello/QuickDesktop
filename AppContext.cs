using QuickDesktop.Models;
using QuickDesktop.Services;
using QuickDesktop.UI;

namespace QuickDesktop;

internal sealed class AppContext : ApplicationContext
{
    private readonly AppSettings _settings;
    private readonly OverlayManager _overlayManager;
    private readonly HotkeyService _hotkeyService;
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _showMenuItem;
    private readonly ToolStripMenuItem _pauseMenuItem;

    private Icon _activeIcon;
    private Icon _pausedIcon;
    private SettingsForm? _openSettingsForm;

    public AppContext()
    {
        _settings = AppSettings.Load();
        _settings.StartWithWindows = StartupService.IsEnabled();

        _overlayManager = new OverlayManager(_settings);
        _overlayManager.OpenSettingsRequested += (_, _) => OpenSettings();

        _hotkeyService = new HotkeyService();
        _hotkeyService.Configure(_settings);
        _hotkeyService.HotkeyPressed += (_, _) => _overlayManager.ToggleOverlay();

        _activeIcon = TrayIconGenerator.CreateAppIcon(isPaused: false);
        _pausedIcon = TrayIconGenerator.CreateAppIcon(isPaused: true);

        var menu = new ContextMenuStrip();

        _showMenuItem = new ToolStripMenuItem($"Mostrar Desktop ({_settings.GetHotkeyDisplayText()})")
        {
            Font = new Font(menu.Font, FontStyle.Bold)
        };
        _showMenuItem.Click += (_, _) => _overlayManager.ToggleOverlay();

        var refreshItem = new ToolStripMenuItem("Atualizar ícones e papel de parede");
        refreshItem.Click += (_, _) => _overlayManager.RefreshDesktopNow();

        _pauseMenuItem = new ToolStripMenuItem("Pausar atalho (usar Win+D nativo)")
        {
            CheckOnClick = true
        };
        _pauseMenuItem.CheckedChanged += (_, _) => UpdatePausedState(_pauseMenuItem.Checked);

        var settingsItem = new ToolStripMenuItem("Configurações...");
        settingsItem.Click += (_, _) => OpenSettings();

        var exitItem = new ToolStripMenuItem("Sair");
        exitItem.Click += (_, _) => ExitThread();

        menu.Items.Add(_showMenuItem);
        menu.Items.Add(refreshItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pauseMenuItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _activeIcon,
            Text = BuildTrayTooltip(),
            ContextMenuStrip = menu,
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _overlayManager.ToggleOverlay();
        };

        bool hookInstalled = _hotkeyService.Start();
        if (!hookInstalled)
        {
            _notifyIcon.ShowBalloonTip(
                4000,
                "QuickDesktop",
                "Não foi possível registrar o gancho de teclado global. Tente executar novamente ou abrir pelo ícone da bandeja.",
                ToolTipIcon.Warning);
        }
        else
        {
            _notifyIcon.ShowBalloonTip(
                3000,
                "QuickDesktop ativo",
                $"Pressione {_settings.GetHotkeyDisplayText()} para ver a cópia do Desktop sem minimizar suas janelas.",
                ToolTipIcon.Info);
        }
    }

    private void UpdatePausedState(bool paused)
    {
        _hotkeyService.IsPaused = paused;
        _notifyIcon.Icon = paused ? _pausedIcon : _activeIcon;
        _notifyIcon.Text = BuildTrayTooltip();
    }

    private string BuildTrayTooltip()
    {
        string text = _hotkeyService.IsPaused
            ? "QuickDesktop (Pausado)"
            : $"QuickDesktop ({_settings.GetHotkeyDisplayText()})";
        return text.Length > 63 ? text.Substring(0, 63) : text;
    }

    private void OpenSettings()
    {
        if (_openSettingsForm is { IsDisposed: false })
        {
            _openSettingsForm.BringToFront();
            _openSettingsForm.Activate();
            return;
        }

        _openSettingsForm = new SettingsForm(_settings, _hotkeyService);
        _openSettingsForm.FormClosed += (_, _) =>
        {
            bool saved = _openSettingsForm.DialogResult == DialogResult.OK;
            _openSettingsForm.Dispose();
            _openSettingsForm = null;

            if (saved)
            {
                _hotkeyService.Configure(_settings);
                _showMenuItem.Text = $"Mostrar Desktop ({_settings.GetHotkeyDisplayText()})";
                _notifyIcon.Text = BuildTrayTooltip();
                _overlayManager.ApplySettingsChanged();
            }
        };
        _openSettingsForm.Show();
    }

    protected override void ExitThreadCore()
    {
        _notifyIcon.Visible = false;
        _hotkeyService.Dispose();
        _overlayManager.Dispose();
        _notifyIcon.Dispose();
        _activeIcon.Dispose();
        _pausedIcon.Dispose();
        base.ExitThreadCore();
    }
}
