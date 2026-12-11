#if NETFRAMEWORK
using System.Web.Script.Serialization;
#else
using System.Text.Json;
using System.Text.Json.Serialization;
#endif

namespace QuickDesktop.Models;

#if !NETFRAMEWORK
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJsonContext : JsonSerializerContext
{
}
#endif

public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}

public sealed class AppSettings
{
    public bool InterceptWinD { get; set; } = true;
    public HotkeyModifiers CustomModifiers { get; set; } = HotkeyModifiers.Alt;
    public Keys CustomKey { get; set; } = Keys.D;
    public bool SingleClickToOpen { get; set; } = false;
    public bool AutoHideOnFocusLoss { get; set; } = true;
    public bool HideAfterLaunch { get; set; } = true;
    public bool ShowTaskbar { get; set; } = true;
    public bool ActiveMonitorOnly { get; set; } = false;
    public int WindowSizePercent { get; set; } = 100;
    public bool StartWithWindows { get; set; } = false;

    private static string SettingsPath =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "QuickDesktop",
            "settings.json");

    public static AppSettings Load()
    {
        try
        {
            var path = SettingsPath;
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
#if NETFRAMEWORK
                var loaded = new JavaScriptSerializer().Deserialize<AppSettings>(json);
#else
                var loaded = JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings);
#endif
                if (loaded is not null)
                {
                    loaded.WindowSizePercent = MathCompat.Clamp(loaded.WindowSizePercent, 40, 100);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fallback to defaults if config is corrupted
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            var path = SettingsPath;
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

#if NETFRAMEWORK
            var json = new JavaScriptSerializer().Serialize(this);
#else
            var json = JsonSerializer.Serialize(this, AppSettingsJsonContext.Default.AppSettings);
#endif
            File.WriteAllText(path, json);
        }
        catch
        {
            // Ignore write errors
        }
    }

    public string GetHotkeyDisplayText()
    {
        if (InterceptWinD)
            return "Win + D";

        var parts = new List<string>();
        if (CustomModifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (CustomModifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (CustomModifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (CustomModifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(FormatKeyName(CustomKey));
        return string.Join(" + ", parts);
    }

    public static string FormatKeyName(Keys key) => key switch
    {
        Keys.Oemtilde => "'",
        Keys.OemMinus => "-",
        Keys.Oemplus => "=",
        Keys.Space => "Espaço",
        Keys.Back => "Backspace",
        Keys.Escape => "Esc",
        _ => key.ToString()
    };
}
