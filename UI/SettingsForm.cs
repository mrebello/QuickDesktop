using QuickDesktop.Models;
using QuickDesktop.Native;
using QuickDesktop.Services;

namespace QuickDesktop.UI;

internal sealed class SettingsForm : Form
{
    private readonly AppSettings _settings;
    private readonly HotkeyService _hotkeyService;

    private readonly RadioButton _rbWinD;
    private readonly RadioButton _rbCustom;
    private readonly TextBox _txtHotkey;
    private readonly CheckBox _chkSingleClick;
    private readonly CheckBox _chkHideAfterLaunch;
    private readonly CheckBox _chkAutoHideFocus;
    private readonly CheckBox _chkShowTaskbar;
    private readonly CheckBox _chkActiveMonitorOnly;
    private readonly CheckBox _chkStartWithWindows;
    private readonly TrackBar _tbWindowSize;
    private readonly NumericUpDown _numWindowSize;
    private readonly Label _lblSizePreview;

    private HotkeyModifiers _capturedModifiers;
    private Keys _capturedKey;
    private bool _wasHookPaused;

    public SettingsForm(AppSettings settings, HotkeyService hotkeyService)
    {
        _settings = settings;
        _hotkeyService = hotkeyService;

        _capturedModifiers = settings.CustomModifiers;
        _capturedKey = settings.CustomKey;

        Text = "Configurações — QuickDesktop";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9.5f);
        Icon = TrayIconGenerator.CreateAppIcon();

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(500, 0),
            Padding = new Padding(16),
            ColumnCount = 1,
            RowCount = 5
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int r = 0; r < 5; r++)
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. Hotkey group
        var grpHotkey = new GroupBox
        {
            Text = "Atalho de Teclado",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 8, 12, 12),
            Margin = new Padding(0, 0, 0, 10)
        };

        var hotkeyPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            RowCount = 3
        };
        hotkeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        hotkeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        hotkeyPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        hotkeyPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        hotkeyPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _rbWinD = new RadioButton
        {
            Text = "Interceptar Win + D (Recomendado)",
            AutoSize = true,
            Checked = settings.InterceptWinD,
            Margin = new Padding(0, 2, 0, 6)
        };
        hotkeyPanel.SetColumnSpan(_rbWinD, 2);
        hotkeyPanel.Controls.Add(_rbWinD, 0, 0);

        _rbCustom = new RadioButton
        {
            Text = "Atalho personalizado:",
            AutoSize = true,
            Checked = !settings.InterceptWinD,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 10, 4)
        };
        hotkeyPanel.Controls.Add(_rbCustom, 0, 1);

        _txtHotkey = new TextBox
        {
            ReadOnly = true,
            Dock = DockStyle.Fill,
            TextAlign = HorizontalAlignment.Center,
            BackColor = SystemColors.Window,
            Text = FormatCustomHotkey(_capturedModifiers, _capturedKey),
            Enabled = !settings.InterceptWinD,
            Margin = new Padding(0, 3, 0, 3)
        };
        _txtHotkey.KeyDown += TxtHotkey_KeyDown;
        hotkeyPanel.Controls.Add(_txtHotkey, 1, 1);

        var lblHint = new Label
        {
            Text = "Clique na caixa acima e pressione a combinação desejada (ex: Alt + D).",
            AutoSize = true,
            MaximumSize = new Size(440, 0),
            ForeColor = SystemColors.GrayText,
            Font = new Font("Segoe UI", 8.2f),
            Margin = new Padding(18, 4, 0, 0)
        };
        hotkeyPanel.SetColumnSpan(lblHint, 2);
        hotkeyPanel.Controls.Add(lblHint, 0, 2);

        _rbWinD.CheckedChanged += (_, _) => _txtHotkey.Enabled = _rbCustom.Checked;
        _rbCustom.CheckedChanged += (_, _) => _txtHotkey.Enabled = _rbCustom.Checked;

        grpHotkey.Controls.Add(hotkeyPanel);
        layout.Controls.Add(grpHotkey, 0, 0);

        // 2. Behavior group
        var grpBehavior = new GroupBox
        {
            Text = "Comportamento",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 10)
        };

        var behaviorPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 6
        };
        behaviorPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int r = 0; r < 6; r++)
            behaviorPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _chkSingleClick = CreateOptionCheckBox("Abrir ícones com clique único (desmarcado = duplo clique / Enter)", settings.SingleClickToOpen);
        _chkHideAfterLaunch = CreateOptionCheckBox("Ocultar o desktop automaticamente após abrir um aplicativo", settings.HideAfterLaunch);
        _chkAutoHideFocus = CreateOptionCheckBox("Ocultar ao clicar em outra janela ou na barra de tarefas", settings.AutoHideOnFocusLoss);
        _chkShowTaskbar = CreateOptionCheckBox("Manter a barra de tarefas do Windows visível", settings.ShowTaskbar);
        _chkActiveMonitorOnly = CreateOptionCheckBox("Abrir apenas no monitor onde está o mouse", settings.ActiveMonitorOnly);
        _chkStartWithWindows = CreateOptionCheckBox("Iniciar automaticamente com o Windows", StartupService.IsEnabled() || settings.StartWithWindows, bottomMargin: 0);

        behaviorPanel.Controls.Add(_chkSingleClick, 0, 0);
        behaviorPanel.Controls.Add(_chkHideAfterLaunch, 0, 1);
        behaviorPanel.Controls.Add(_chkAutoHideFocus, 0, 2);
        behaviorPanel.Controls.Add(_chkShowTaskbar, 0, 3);
        behaviorPanel.Controls.Add(_chkActiveMonitorOnly, 0, 4);
        behaviorPanel.Controls.Add(_chkStartWithWindows, 0, 5);

        grpBehavior.Controls.Add(behaviorPanel);
        layout.Controls.Add(grpBehavior, 0, 1);

        // 3. Window size percentage group
        var grpSize = new GroupBox
        {
            Text = "Tamanho da Janela do Desktop",
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(12, 8, 12, 10),
            Margin = new Padding(0, 0, 0, 10)
        };

        var sizePanel = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 3,
            RowCount = 2
        };
        sizePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sizePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sizePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sizePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        sizePanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        int initialPercent = MathCompat.Clamp(settings.WindowSizePercent, 40, 100);

        _tbWindowSize = new TrackBar
        {
            Minimum = 40,
            Maximum = 100,
            TickFrequency = 10,
            SmallChange = 5,
            LargeChange = 10,
            Value = initialPercent,
            Dock = DockStyle.Fill,
            AutoSize = false,
            Height = 32,
            Margin = new Padding(0, 2, 8, 0)
        };

        _numWindowSize = new NumericUpDown
        {
            Minimum = 40,
            Maximum = 100,
            Value = initialPercent,
            Width = 64,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 4, 0)
        };

        var lblPercentSign = new Label
        {
            Text = "%",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 7, 0, 0)
        };

        _lblSizePreview = new Label
        {
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Font = new Font("Segoe UI", 8.2f),
            Margin = new Padding(2, 2, 0, 0)
        };

        bool syncingSize = false;
        _tbWindowSize.ValueChanged += (_, _) =>
        {
            if (syncingSize) return;
            syncingSize = true;
            _numWindowSize.Value = _tbWindowSize.Value;
            UpdateSizePreview();
            syncingSize = false;
        };
        _numWindowSize.ValueChanged += (_, _) =>
        {
            if (syncingSize) return;
            syncingSize = true;
            _tbWindowSize.Value = (int)_numWindowSize.Value;
            UpdateSizePreview();
            syncingSize = false;
        };
        _chkShowTaskbar.CheckedChanged += (_, _) => UpdateSizePreview();

        sizePanel.Controls.Add(_tbWindowSize, 0, 0);
        sizePanel.Controls.Add(_numWindowSize, 1, 0);
        sizePanel.Controls.Add(lblPercentSign, 2, 0);
        sizePanel.SetColumnSpan(_lblSizePreview, 3);
        sizePanel.Controls.Add(_lblSizePreview, 0, 1);

        grpSize.Controls.Add(sizePanel);
        layout.Controls.Add(grpSize, 0, 2);

        UpdateSizePreview();

        // 4. Tip label
        var lblTip = new Label
        {
            Text = "Dica: segure Ctrl ao abrir um ícone para manter o desktop visível e abrir vários apps.",
            AutoSize = true,
            MaximumSize = new Size(465, 0),
            ForeColor = SystemColors.GrayText,
            Font = new Font("Segoe UI", 8.5f),
            Margin = new Padding(2, 0, 0, 12)
        };
        layout.Controls.Add(lblTip, 0, 3);

        // 5. Buttons
        var btnPanel = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0)
        };

        var btnCancel = new Button
        {
            Text = "Cancelar",
            DialogResult = DialogResult.Cancel,
            Width = 96,
            Height = 32,
            Margin = new Padding(0)
        };

        var btnSave = new Button
        {
            Text = "Salvar",
            Width = 96,
            Height = 32,
            Margin = new Padding(0, 0, 8, 0)
        };
        btnSave.Click += BtnSave_Click;

        btnPanel.Controls.Add(btnCancel);
        btnPanel.Controls.Add(btnSave);
        layout.Controls.Add(btnPanel, 0, 4);

        AcceptButton = btnSave;
        CancelButton = btnCancel;
        Controls.Add(layout);
    }

    private static CheckBox CreateOptionCheckBox(string text, bool isChecked, int bottomMargin = 6) =>
        new()
        {
            Text = text,
            AutoSize = true,
            Checked = isChecked,
            Margin = new Padding(0, 2, 0, bottomMargin)
        };

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Pause global hook while Settings dialog is open so user can safely record a new hotkey
        _wasHookPaused = _hotkeyService.IsPaused;
        _hotkeyService.IsPaused = true;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _hotkeyService.IsPaused = _wasHookPaused;
        base.OnFormClosed(e);
    }

    private void TxtHotkey_KeyDown(object? sender, KeyEventArgs e)
    {
        e.SuppressKeyPress = true;
        e.Handled = true;

        var keyCode = e.KeyCode;
        if (keyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            return;

        var mods = HotkeyModifiers.None;
        if (e.Control) mods |= HotkeyModifiers.Control;
        if (e.Alt) mods |= HotkeyModifiers.Alt;
        if (e.Shift) mods |= HotkeyModifiers.Shift;
        if (Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN))
            mods |= HotkeyModifiers.Win;

        bool isFunctionKey = keyCode >= Keys.F1 && keyCode <= Keys.F24;
        if (mods == HotkeyModifiers.None && !isFunctionKey)
        {
            MessageBox.Show(
                this,
                "Inclua pelo menos uma tecla modificadora (Ctrl, Alt, Shift ou Win) ou use uma tecla de função (F1–F12).",
                "Atalho inválido",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
            return;
        }

        _capturedModifiers = mods;
        _capturedKey = keyCode;
        _txtHotkey.Text = FormatCustomHotkey(mods, keyCode);
    }

    private void BtnSave_Click(object? sender, EventArgs e)
    {
        _settings.InterceptWinD = _rbWinD.Checked;
        _settings.CustomModifiers = _capturedModifiers;
        _settings.CustomKey = _capturedKey;
        _settings.SingleClickToOpen = _chkSingleClick.Checked;
        _settings.HideAfterLaunch = _chkHideAfterLaunch.Checked;
        _settings.AutoHideOnFocusLoss = _chkAutoHideFocus.Checked;
        _settings.ShowTaskbar = _chkShowTaskbar.Checked;
        _settings.ActiveMonitorOnly = _chkActiveMonitorOnly.Checked;
        _settings.WindowSizePercent = (int)_numWindowSize.Value;
        _settings.StartWithWindows = _chkStartWithWindows.Checked;

        _settings.Save();
        StartupService.SetEnabled(_settings.StartWithWindows);

        DialogResult = DialogResult.OK;
        Close();
    }

    private void UpdateSizePreview()
    {
        int percent = (int)_numWindowSize.Value;
        var primary = Screen.PrimaryScreen;
        if (primary is null)
        {
            _lblSizePreview.Text = $"Escala da janela: {percent}%";
            return;
        }

        var baseArea = _chkShowTaskbar.Checked ? primary.WorkingArea : primary.Bounds;
        int w = percent >= 100 ? baseArea.Width : Math.Max(320, (int)Math.Round(baseArea.Width * (percent / 100.0)));
        int h = percent >= 100 ? baseArea.Height : Math.Max(240, (int)Math.Round(baseArea.Height * (percent / 100.0)));

        _lblSizePreview.Text = percent >= 100
            ? $"Tela cheia ({w} × {h} px no monitor principal)"
            : $"Janela centralizada ({w} × {h} px — {percent}% do monitor principal)";
    }

    private static string FormatCustomHotkey(HotkeyModifiers mods, Keys key)
    {
        var parts = new List<string>();
        if (mods.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (mods.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (mods.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(AppSettings.FormatKeyName(key));
        return string.Join(" + ", parts);
    }
}
