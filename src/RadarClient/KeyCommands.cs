using System.Text.Json;
using Avalonia.Input;
using vatsys;

namespace RadarClient;

/// <summary>一个按键命令：键盘主键或鼠标键 + 修饰键（vatSys 用 System.Windows.Forms.Keys 的 KeyCode | Modifiers）。</summary>
public readonly record struct KeyBinding(Key Key, KeyModifiers Modifiers, MouseButton Mouse = MouseButton.None)
{
    public static readonly KeyBinding None = new(Key.None, KeyModifiers.None);

    public bool Matches(KeyEventArgs e)
    {
        var key = EffectiveKey(e);
        return Key != Key.None && key == Key && Normalize(key, e.KeyModifiers) == Modifiers;
    }

    /// <summary>鼠标键 + 修饰键。</summary>
    public static KeyBinding FromMouse(MouseButton button, KeyModifiers modifiers) =>
        new(Key.None, Normalize(Key.None, modifiers), button);

    /// <summary>
    /// 中文输入法打开时字母、数字等键到达时是 ImeProcessed，按物理键位换回原来的键。
    /// </summary>
    public static Key EffectiveKey(KeyEventArgs e) =>
        e.Key == Key.ImeProcessed && e.PhysicalKey != PhysicalKey.None ? e.PhysicalKey.ToQwertyKey() : e.Key;

    /// <summary>只保留 Shift / Ctrl / Alt；修饰键本身作为命令（如左 Shift）时去掉它自己的标志。</summary>
    public static KeyModifiers Normalize(Key key, KeyModifiers modifiers) => key switch
    {
        Key.LeftShift or Key.RightShift => modifiers & ~KeyModifiers.Shift,
        Key.LeftCtrl or Key.RightCtrl => modifiers & ~KeyModifiers.Control,
        Key.LeftAlt or Key.RightAlt => modifiers & ~KeyModifiers.Alt,
        _ => modifiers
    } & (KeyModifiers.Shift | KeyModifiers.Control | KeyModifiers.Alt);

    /// <summary>按 vatSys KeyboardSettingsWindow.SetText：修饰键前缀 + 键名（WinForms Keys 的名称）。</summary>
    public override string ToString()
    {
        if (this == None) return "None";
        var prefix = Modifiers.HasFlag(KeyModifiers.Shift) ? "Shift "
            : Modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl "
            : Modifiers.HasFlag(KeyModifiers.Alt) ? "Alt " : "";
        return prefix + (Mouse != MouseButton.None ? MouseName(Mouse) : KeyName(Key));
    }

    private static string MouseName(MouseButton button) => button switch
    {
        MouseButton.Left => "鼠标左键",
        MouseButton.Right => "鼠标右键",
        MouseButton.Middle => "鼠标中键",
        MouseButton.XButton1 => "鼠标侧键 1",
        MouseButton.XButton2 => "鼠标侧键 2",
        _ => button.ToString()
    };

    private static string KeyName(Key key) => key switch
    {
        Key.Enter => "Return",
        Key.PageDown => "Next",
        Key.LeftShift => "LShiftKey",
        Key.RightShift => "RShiftKey",
        Key.LeftCtrl => "LControlKey",
        Key.RightCtrl => "RControlKey",
        Key.LeftAlt => "LMenu",
        Key.RightAlt => "RMenu",
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemQuestion => "/",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemPipe => "\\",
        Key.OemTilde => "`",
        _ => key.ToString()
    };

    private const string MousePrefix = "Mouse:";

    public string Serialize() => Mouse != MouseButton.None ? $"{Modifiers}|{MousePrefix}{Mouse}" : $"{Modifiers}|{Key}";

    public static KeyBinding Parse(string text)
    {
        var parts = text.Split('|');
        if (parts.Length != 2 || !Enum.TryParse<KeyModifiers>(parts[0], out var m)) return None;
        if (parts[1].StartsWith(MousePrefix, StringComparison.Ordinal))
            return Enum.TryParse<MouseButton>(parts[1][MousePrefix.Length..], out var b) ? FromMouse(b, m) : None;
        return Enum.TryParse<Key>(parts[1], out var k) ? new KeyBinding(k, m) : None;
    }
}

/// <summary>
/// 按键命令，名称与默认值同 vatSys Properties.Keys / InputMaps（PTT1 = 左 Shift，PTT2 = 右 Ctrl）。
/// 用户修改保存在 %AppData%\CanRadarClient\keys.json；“恢复默认”删除该文件。
/// </summary>
public static class KeyCommands
{
    private static readonly (string Name, KeyBinding Key)[] Defaults =
    [
        ("Accept", new(Key.Enter, KeyModifiers.None)), ("Handoff", new(Key.Add, KeyModifiers.None)),
        ("QuickLook", new(Key.F3, KeyModifiers.None)), ("Route", new(Key.Subtract, KeyModifiers.None)),
        ("SRP", new(Key.Multiply, KeyModifiers.None)), ("DefaultASD", new(Key.Home, KeyModifiers.None)),
        ("Store", new(Key.Insert, KeyModifiers.None)), ("Restore", new(Key.Delete, KeyModifiers.None)),
        ("Offcenter", new(Key.PageUp, KeyModifiers.None)), ("PanUp", new(Key.Up, KeyModifiers.None)),
        ("PanDown", new(Key.Down, KeyModifiers.None)), ("PanLeft", new(Key.Left, KeyModifiers.None)),
        ("PanRight", new(Key.Right, KeyModifiers.None)), ("BRL", new(Key.Back, KeyModifiers.None)),
        ("LATC", new(Key.F2, KeyModifiers.None)), ("TOP", new(Key.F1, KeyModifiers.None)),
        ("HideRoutes", new(Key.Subtract, KeyModifiers.Shift)), ("Find", new(Key.F4, KeyModifiers.None)),
        ("Quicktext", new(Key.F5, KeyModifiers.None)), ("RangeInc", new(Key.PageDown, KeyModifiers.None)),
        ("RanceDec", new(Key.End, KeyModifiers.None)), ("Reroute", new(Key.Divide, KeyModifiers.None)),
        ("Grib", new(Key.F12, KeyModifiers.None)), ("Recenter", new(Key.Delete, KeyModifiers.Shift)),
        ("ContactMe", new(Key.F6, KeyModifiers.None)), ("TextArea", new(Key.F9, KeyModifiers.None)),
        ("Inhibit", new(Key.Add, KeyModifiers.Shift)), ("UPR", new(Key.Multiply, KeyModifiers.Control)),
        ("AddLatLong", new(Key.F10, KeyModifiers.None)), ("DeleteAllLatLong", new(Key.F10, KeyModifiers.Shift)),
        // vatSys InputMaps（语音按键；vatSys 还能用摇杆，这里只支持键盘和鼠标）
        ("PTT1", new(Key.LeftShift, KeyModifiers.None)), ("PTT2", new(Key.RightCtrl, KeyModifiers.None)),
        ("PTT3", KeyBinding.None), ("PTT4", KeyBinding.None),
        ("MicMuteToggle", KeyBinding.None), ("PushToMute", KeyBinding.None),
    ];

    /// <summary>语音按键（vatSys InputMaps），与键盘命令分开检查冲突。</summary>
    public static readonly IReadOnlySet<string> InputMaps =
        new HashSet<string> { "PTT1", "PTT2", "PTT3", "PTT4", "MicMuteToggle", "PushToMute" };

    private static readonly Dictionary<string, KeyBinding> Current = new();
    private static string FilePath => Path.Combine(Helpers.GetClientDataFolder(), "keys.json");

    public static event Action? Changed;

    static KeyCommands() => Load();

    public static KeyBinding Get(string name) => Current.TryGetValue(name, out var k) ? k : KeyBinding.None;

    public static bool Is(string name, KeyEventArgs e) => Get(name).Matches(e);

    /// <summary>同 vatSys ToggleButton_KeyUp：同组里已被其他命令占用时不改，返回占用它的命令名。</summary>
    public static string? Set(string name, KeyBinding key)
    {
        if (key != KeyBinding.None)
        {
            var group = InputMaps.Contains(name);
            var owner = Current.FirstOrDefault(p => p.Key != name && InputMaps.Contains(p.Key) == group && p.Value == key).Key;
            if (owner != null) return owner;
        }
        Current[name] = key;
        Save();
        Changed?.Invoke();
        return null;
    }

    public static void Reset()
    {
        Current.Clear();
        foreach (var (name, key) in Defaults) Current[name] = key;
        try { File.Delete(FilePath); } catch (IOException) { }
        Changed?.Invoke();
    }

    private static void Load()
    {
        foreach (var (name, key) in Defaults) Current[name] = key;
        try
        {
            if (!File.Exists(FilePath)) return;
            var saved = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(FilePath));
            if (saved == null) return;
            foreach (var (name, text) in saved)
                if (Current.ContainsKey(name)) Current[name] = KeyBinding.Parse(text);
        }
        catch (Exception ex) { Errors.Add(new Exception("无法读取按键设置：" + ex.Message), "按键设置"); }
    }

    private static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            var data = Current.ToDictionary(p => p.Key, p => p.Value.Serialize());
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Errors.Add(new Exception("无法保存按键设置：" + ex.Message), "按键设置"); }
    }
}
