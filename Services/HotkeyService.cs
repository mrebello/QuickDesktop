using System.Diagnostics;
using System.Runtime.InteropServices;
using QuickDesktop.Models;
using QuickDesktop.Native;

namespace QuickDesktop.Services;

internal sealed class HotkeyService : IDisposable
{
    private readonly Win32.LowLevelKeyboardProc _hookProc;
    private readonly SynchronizationContext? _uiContext;
    private IntPtr _hookHandle = IntPtr.Zero;

    private bool _interceptWinD = true;
    private HotkeyModifiers _customModifiers = HotkeyModifiers.Alt;
    private Keys _customKey = Keys.D;

    private bool _hotkeyHeld;
    private uint _swallowedVk;

    public bool IsPaused { get; set; }

    public event EventHandler? HotkeyPressed;

    public HotkeyService()
    {
        _uiContext = SynchronizationContext.Current;
        _hookProc = HookCallback;
    }

    public void Configure(AppSettings settings)
    {
        _interceptWinD = settings.InterceptWinD;
        _customModifiers = settings.CustomModifiers;
        _customKey = settings.CustomKey;
        _hotkeyHeld = false;
        _swallowedVk = 0;
    }

    public bool Start()
    {
        if (_hookHandle != IntPtr.Zero)
            return true;

        using var curProcess = Process.GetCurrentProcess();
        using var curModule = curProcess.MainModule;
        IntPtr moduleHandle = Win32.GetModuleHandle(curModule?.ModuleName);

        _hookHandle = Win32.SetWindowsHookEx(Win32.WH_KEYBOARD_LL, _hookProc, moduleHandle, 0);
        return _hookHandle != IntPtr.Zero;
    }

    public void Stop()
    {
        if (_hookHandle != IntPtr.Zero)
        {
            Win32.UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _hotkeyHeld = false;
        _swallowedVk = 0;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !IsPaused)
        {
            int msg = wParam.ToInt32();
            var kbd = Marshal.PtrToStructure<Win32.KBDLLHOOKSTRUCT>(lParam);

            // Never intercept our own injected mask keystrokes
            if ((kbd.flags & Win32.LLKHF_INJECTED) == 0)
            {
                bool isKeyDown = msg == Win32.WM_KEYDOWN || msg == Win32.WM_SYSKEYDOWN;
                bool isKeyUp = msg == Win32.WM_KEYUP || msg == Win32.WM_SYSKEYUP;

                uint targetVk = (uint)(_interceptWinD ? Keys.D : _customKey);
                var targetMods = _interceptWinD ? HotkeyModifiers.Win : _customModifiers;

                if (isKeyDown && kbd.vkCode == targetVk)
                {
                    var currentMods = GetCurrentModifiers();
                    if (currentMods == targetMods)
                    {
                        if (!_hotkeyHeld)
                        {
                            _hotkeyHeld = true;
                            _swallowedVk = kbd.vkCode;

                            // Suppress Start Menu opening when releasing Win key after intercepting Win+<Key>
                            if (targetMods.HasFlag(HotkeyModifiers.Win))
                                SendStartMenuSuppressionMask();

                            RaiseHotkeyPressed();
                        }

                        // Swallow both initial press and auto-repeat
                        return (IntPtr)1;
                    }
                }
                else if (isKeyUp)
                {
                    if (_swallowedVk != 0 && kbd.vkCode == _swallowedVk)
                    {
                        _hotkeyHeld = false;
                        _swallowedVk = 0;
                        return (IntPtr)1;
                    }

                    // Reset held flag if a modifier key was released first
                    if (IsModifierVk(kbd.vkCode))
                    {
                        _hotkeyHeld = false;
                    }
                }
            }
        }

        return Win32.CallNextHookEx(_hookHandle, nCode, wParam, lParam);
    }

    private static HotkeyModifiers GetCurrentModifiers()
    {
        var mods = HotkeyModifiers.None;
        if (Win32.IsKeyDown(Win32.VK_LWIN) || Win32.IsKeyDown(Win32.VK_RWIN))
            mods |= HotkeyModifiers.Win;
        if (Win32.IsKeyDown(Win32.VK_CONTROL) || Win32.IsKeyDown(Win32.VK_LCONTROL) || Win32.IsKeyDown(Win32.VK_RCONTROL))
            mods |= HotkeyModifiers.Control;
        if (Win32.IsKeyDown(Win32.VK_MENU) || Win32.IsKeyDown(Win32.VK_LMENU) || Win32.IsKeyDown(Win32.VK_RMENU))
            mods |= HotkeyModifiers.Alt;
        if (Win32.IsKeyDown(Win32.VK_SHIFT) || Win32.IsKeyDown(Win32.VK_LSHIFT) || Win32.IsKeyDown(Win32.VK_RSHIFT))
            mods |= HotkeyModifiers.Shift;
        return mods;
    }

    private static bool IsModifierVk(uint vk) =>
        vk is Win32.VK_LWIN or Win32.VK_RWIN
            or Win32.VK_SHIFT or Win32.VK_LSHIFT or Win32.VK_RSHIFT
            or Win32.VK_CONTROL or Win32.VK_LCONTROL or Win32.VK_RCONTROL
            or Win32.VK_MENU or Win32.VK_LMENU or Win32.VK_RMENU;

    private static void SendStartMenuSuppressionMask()
    {
        var inputs = new Win32.INPUT[2];
        inputs[0].type = Win32.INPUT_KEYBOARD;
        inputs[0].U.ki = new Win32.KEYBDINPUT { wVk = Win32.VK_NONAME, dwFlags = 0 };

        inputs[1].type = Win32.INPUT_KEYBOARD;
        inputs[1].U.ki = new Win32.KEYBDINPUT { wVk = Win32.VK_NONAME, dwFlags = Win32.KEYEVENTF_KEYUP };

        Win32.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Win32.INPUT>());
    }

    private void RaiseHotkeyPressed()
    {
        if (_uiContext is not null)
            _uiContext.Post(_ => HotkeyPressed?.Invoke(this, EventArgs.Empty), null);
        else
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        Stop();
    }
}
