using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RadarClient.Voice;

/// <summary>
/// PTT 按键（按键设置里的 PTT1–PTT4，vatSys InputMaps）：PTT1 / PTT2 = 地空，PTT3 / PTT4 = 内话。
/// <list type="bullet">
/// <item>Windows：低级键盘钩子（WH_KEYBOARD_LL），程序不在前台也能发话；只观察、不吞键。
/// 绑了鼠标键时另外轮询鼠标键状态（不用鼠标钩子，免得拖慢光标）。</item>
/// <item>其他系统：只在本程序的窗口有焦点时生效（窗口级 KeyDown / KeyUp）。</item>
/// </list>
/// 按下时如果绑定带修饰键，要求修饰键同时按着；松开主键即松开 PTT。
/// </summary>
internal static class PttInput
{
    private static readonly string[] Radio = ["PTT1", "PTT2"];
    private static readonly string[] Line = ["PTT3", "PTT4"];
    private static readonly HashSet<string> Down = new();
    private static readonly object Sync = new();
    private static Thread? _hookThread;
    private static bool _hooked;

    /// <summary>启动全局钩子（Windows）。其他系统什么也不做，靠 <see cref="AttachWindow"/>。</summary>
    public static void Start()
    {
        if (!OperatingSystem.IsWindows() || _hookThread is not null) return;
        _hookThread = new Thread(HookLoop) { IsBackground = true, Name = "PTT keyboard hook" };
        _hookThread.Start();
        new Thread(MouseLoop) { IsBackground = true, Name = "PTT mouse poll" }.Start();
    }

    /// <summary>窗口级按键（钩子装不上或不是 Windows 时生效）。主窗口、第二 ASD、地面窗口都挂上。</summary>
    public static void AttachWindow(Window window)
    {
        window.AddHandler(InputElement.KeyDownEvent, (_, e) => { if (!_hooked) OnKey(KeyBinding.EffectiveKey(e), e.KeyModifiers, true); },
            RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.KeyUpEvent, (_, e) => { if (!_hooked) OnKey(KeyBinding.EffectiveKey(e), e.KeyModifiers, false); },
            RoutingStrategies.Tunnel, handledEventsToo: true);
        if (!OperatingSystem.IsWindows())
        {
            window.AddHandler(InputElement.PointerPressedEvent, (_, e) =>
                OnMouse(e.GetCurrentPoint(window).Properties.PointerUpdateKind.GetMouseButton(), e.KeyModifiers, true), RoutingStrategies.Tunnel, handledEventsToo: true);
            window.AddHandler(InputElement.PointerReleasedEvent, (_, e) => OnMouse(e.InitialPressMouseButton, e.KeyModifiers, false),
                RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        window.Deactivated += (_, _) => { if (!_hooked) ReleaseAll(); };
    }

    private static void OnKey(Key key, KeyModifiers modifiers, bool down)
    {
        if (key != Key.None) OnInput(b => b.Key == key, KeyBinding.Normalize(key, modifiers), down);
    }

    private static void OnMouse(MouseButton button, KeyModifiers modifiers, bool down)
    {
        if (button != MouseButton.None) OnInput(b => b.Mouse == button, KeyBinding.Normalize(Key.None, modifiers), down);
    }

    private static void OnInput(Func<KeyBinding, bool> match, KeyModifiers modifiers, bool down)
    {
        foreach (var name in Radio.Concat(Line))
        {
            var binding = KeyCommands.Get(name);
            if (!match(binding)) continue;
            bool changed;
            lock (Sync)
                changed = down
                    ? modifiers.HasFlag(binding.Modifiers) && Down.Add(name)
                    : Down.Remove(name);
            if (changed) Report(Radio.Contains(name));
        }
    }

    private static void Report(bool radio)
    {
        bool active;
        lock (Sync) active = (radio ? Radio : Line).Any(Down.Contains);
        VoiceEngine.Instance.Ptt(radio, active);
    }

    private static void ReleaseAll()
    {
        bool radio, line;
        lock (Sync)
        {
            radio = Radio.Any(Down.Contains);
            line = Line.Any(Down.Contains);
            Down.Clear();
        }
        if (radio) VoiceEngine.Instance.Ptt(true, false);
        if (line) VoiceEngine.Instance.Ptt(false, false);
    }

    // ---------- Windows 低级键盘钩子 ----------

    private const int WH_KEYBOARD_LL = 13, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    private static HookProc? _proc; // 保持引用，否则委托被回收后钩子回调会崩

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct { public uint VkCode, ScanCode, Flags, Time; public IntPtr ExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg { public IntPtr Hwnd; public uint Message; public IntPtr WParam, LParam; public uint Time; public int X, Y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Msg msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll")] private static extern IntPtr GetModuleHandle(string? name);

    private static void HookLoop()
    {
        _proc = HookCallback;
        var hook = SetWindowsHookEx(WH_KEYBOARD_LL, _proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero)
        {
            VoiceLog.Info("全局 PTT 钩子安装失败，PTT 只在程序窗口有焦点时可用");
            return;
        }
        _hooked = true;
        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
    }

    private static IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            var message = (int)wParam;
            var down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
            if (down || message is WM_KEYUP or WM_SYSKEYUP)
            {
                var info = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                if (FromVirtualKey((int)info.VkCode) is { } key && key != Key.None)
                {
                    try { OnKey(key, CurrentModifiers(), down); }
                    catch (Exception ex) { VoiceLog.Error("PTT 按键处理失败", ex); }
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private static KeyModifiers CurrentModifiers()
    {
        var modifiers = KeyModifiers.None;
        if (GetAsyncKeyState(0x10) < 0) modifiers |= KeyModifiers.Shift;
        if (GetAsyncKeyState(0x11) < 0) modifiers |= KeyModifiers.Control;
        if (GetAsyncKeyState(0x12) < 0) modifiers |= KeyModifiers.Alt;
        return modifiers;
    }

    private static readonly (MouseButton Button, int Vk)[] MouseKeys =
        [(MouseButton.Left, 1), (MouseButton.Right, 2), (MouseButton.Middle, 4), (MouseButton.XButton1, 5), (MouseButton.XButton2, 6)];

    /// <summary>有 PTT 绑了鼠标键时每 15 毫秒看一次鼠标键；没有时只是隔一会儿检查设置。</summary>
    private static void MouseLoop()
    {
        bool[]? before = null;
        while (true)
        {
            try
            {
                if (!Radio.Concat(Line).Any(n => KeyCommands.Get(n).Mouse != MouseButton.None))
                {
                    before = null;
                    Thread.Sleep(250);
                    continue;
                }
                var now = MouseKeys.Select(m => GetAsyncKeyState(m.Vk) < 0).ToArray();
                // 刚开始看时已按着的键（例如正在录入的那一下）不算按下
                for (int i = 0; before != null && i < now.Length; i++)
                    if (now[i] != before[i]) OnMouse(MouseKeys[i].Button, CurrentModifiers(), now[i]);
                before = now;
            }
            catch (Exception ex) { VoiceLog.Error("PTT 鼠标键处理失败", ex); }
            Thread.Sleep(15);
        }
    }

    /// <summary>Windows 虚拟键码 → Avalonia Key（PTT 常用的键）。</summary>
    internal static Key? FromVirtualKey(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => Key.A + (vk - 0x41),
        >= 0x30 and <= 0x39 => Key.D0 + (vk - 0x30),
        >= 0x60 and <= 0x69 => Key.NumPad0 + (vk - 0x60),
        >= 0x70 and <= 0x87 => Key.F1 + (vk - 0x70),
        0xA0 => Key.LeftShift, 0xA1 => Key.RightShift,
        0xA2 => Key.LeftCtrl, 0xA3 => Key.RightCtrl,
        0xA4 => Key.LeftAlt, 0xA5 => Key.RightAlt,
        0x20 => Key.Space, 0x0D => Key.Enter, 0x09 => Key.Tab, 0x1B => Key.Escape, 0x08 => Key.Back,
        0x2D => Key.Insert, 0x2E => Key.Delete, 0x24 => Key.Home, 0x23 => Key.End, 0x21 => Key.PageUp, 0x22 => Key.PageDown,
        0x25 => Key.Left, 0x26 => Key.Up, 0x27 => Key.Right, 0x28 => Key.Down,
        0x14 => Key.CapsLock, 0x13 => Key.Pause, 0x91 => Key.Scroll, 0x90 => Key.NumLock,
        0x6A => Key.Multiply, 0x6B => Key.Add, 0x6D => Key.Subtract, 0x6E => Key.Decimal, 0x6F => Key.Divide,
        0xBA => Key.OemSemicolon, 0xBB => Key.OemPlus, 0xBC => Key.OemComma, 0xBD => Key.OemMinus,
        0xBE => Key.OemPeriod, 0xBF => Key.OemQuestion, 0xC0 => Key.OemTilde,
        0xDB => Key.OemOpenBrackets, 0xDC => Key.OemPipe, 0xDD => Key.OemCloseBrackets, 0xDE => Key.OemQuotes,
        _ => null
    };
}
