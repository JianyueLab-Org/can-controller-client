using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys KeyboardSettingsWindow：每个命令一个按钮，显示当前按键。
/// 左键点按钮进入录入（按下状态），再按一个键或鼠标键（可带 Shift / Ctrl / Alt）即保存；单独按左 / 右 Shift、Ctrl 也可作为按键，
/// 语音按键还可用单独的 Alt、Win。不带修饰键的鼠标左、右键留给界面和雷达操作，不能作为按键。
/// 录入中按 Esc（不带修饰键）或未录入时中键点按钮，清除该命令的按键（因此 Esc 本身不能作为命令按键）；再点一次或窗口失去激活取消录入。已被其他命令占用时不改并报错（同 vatSys）。
/// “恢复默认”确认后恢复 vatSys 的默认按键。设置保存在 keys.json，立即生效。
/// </summary>
public partial class KeyboardSettingsWindow : Window
{
    private readonly Dictionary<ToggleButton, string> _buttons;
    private ToggleButton? _recording;
    private Key _pendingModifier = Key.None;
    private bool _swallowRelease; // 录入用的那次鼠标按下，松开时不再触发按钮或“中键清除”

    public KeyboardSettingsWindow()
    {
        InitializeComponent();
        _buttons = new()
        {
            [acceptToggleButton] = "Accept", [handoffToggleButton] = "Handoff", [inhibitToggleButton] = "Inhibit",
            [quicklookToggleButton] = "QuickLook", [routeToggleButton] = "Route", [rerouteToggleButton] = "Reroute",
            [srpToggleButton] = "SRP", [uprToggleButton] = "UPR", [defaultToggleButton] = "DefaultASD",
            [storeToggleButton] = "Store", [restoreToggleButton] = "Restore", [offcenterToggleButton] = "Offcenter",
            [recenterToggleButton] = "Recenter", [panupToggleButton] = "PanUp", [pandownToggleButton] = "PanDown",
            [panleftToggleButton] = "PanLeft", [panrightToggleButton] = "PanRight", [rangeincToggleButton] = "RangeInc",
            [rangedecToggleButton] = "RanceDec", [brlToggleButton] = "BRL", [latcToggleButton] = "LATC",
            [topToggleButton] = "TOP", [hiderteToggleButton] = "HideRoutes", [findToggleButton] = "Find",
            [contactMeToggleButton] = "ContactMe", [txaToggleButton] = "TextArea", [latlonToggleButton] = "AddLatLong",
            [clearLatlonToggleButton] = "DeleteAllLatLong", [gribToggleButton] = "Grib", [textToggleButton] = "Quicktext",
            [ptt1ToggleButton] = "PTT1", [ptt2ToggleButton] = "PTT2", [ptt3ToggleButton] = "PTT3", [ptt4ToggleButton] = "PTT4",
            [muteToggleButton] = "MicMuteToggle", [ptmToggleButton] = "PushToMute",
        };
        foreach (var (button, _) in _buttons)
        {
            button.IsCheckedChanged += (_, _) => OnCheckedChanged(button);
            // 关掉输入法，字母键才能按原键名到达（否则中文输入法下都是 ImeProcessed）
            InputMethod.SetIsInputMethodEnabled(button, false);
            button.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                if (e.Handled || e.InitialPressMouseButton != MouseButton.Middle) return;
                e.Handled = true;
                Assign(button, KeyBinding.None);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        InputMethod.SetIsInputMethodEnabled(this, false);
        // 录入状态不随焦点取消（点按钮时窗口激活会把焦点还给别的控件，录入就被立刻取消了），只在窗口失去激活时取消
        Deactivated += (_, _) => { if (_recording is { } b) b.IsChecked = false; };
        AddHandler(KeyDownEvent, OnRecordKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnRecordKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnRecordPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (!_swallowRelease) return;
            _swallowRelease = false;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        defaultButton.Click += async (_, _) =>
        {
            if (!await GenericConfirmationWindow.Show(this, "恢复默认按键", "此操作无法撤销，确定吗？")) return;
            KeyCommands.Reset();
            LoadKeys();
        };
        LoadKeys();
    }

    private void LoadKeys()
    {
        foreach (var (button, name) in _buttons) button.Content = KeyCommands.Get(name).ToString();
    }

    private void OnCheckedChanged(ToggleButton button)
    {
        if (button.IsChecked == true)
        {
            if (_recording != null && _recording != button) _recording.IsChecked = false;
            _recording = button;
            _pendingModifier = Key.None;
            button.Content = "请按键或鼠标键…";
            button.Focus();
        }
        else
        {
            if (_recording == button) _recording = null;
            button.Content = KeyCommands.Get(_buttons[button]).ToString();
        }
    }

    private void OnRecordPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _swallowRelease = false;
        if (_recording is not { } button) return;
        var key = KeyBinding.FromMouse(e.GetCurrentPoint(this).Properties.PointerUpdateKind.GetMouseButton(), e.KeyModifiers);
        // 单独左键照常点界面（再点一次取消、换一个命令、关闭窗口）
        if (key.Mouse == MouseButton.None || key is { Mouse: MouseButton.Left, Modifiers: KeyModifiers.None }) return;
        e.Handled = _swallowRelease = true;
        _pendingModifier = Key.None;
        if (key is { Mouse: MouseButton.Right, Modifiers: KeyModifiers.None })
        {
            Errors.Add(new Exception("鼠标右键用于雷达平移和标牌菜单，要和 Shift / Ctrl / Alt 一起按才能作为命令按键。"), "按键设置");
            return;
        }
        Assign(button, key);
    }

    private void OnRecordKeyDown(object? sender, KeyEventArgs e)
    {
        if (_recording is not { } button) return;
        e.Handled = true; // 录入时任何键（含回车、空格、Tab）都不触发按钮或切换焦点
        var pressed = KeyBinding.EffectiveKey(e);
        if (pressed is Key.None or Key.ImeProcessed) return;
        if (pressed == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            Assign(button, KeyBinding.None); // 录入中按 Esc：去除这个命令的按键
            return;
        }
        switch (pressed)
        {
            // 单独的 Alt / Win 会打开菜单栏 / 开始菜单，只允许语音按键使用
            case Key.LWin or Key.RWin or Key.LeftAlt or Key.RightAlt when !KeyCommands.InputMaps.Contains(_buttons[button]):
                if (pressed is Key.LeftAlt or Key.RightAlt) return; // 可能是 Alt 组合键的开头
                Errors.Add(new Exception("不能用 " + e.Key + " 作为命令按键。"), "按键设置");
                return;
            case Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt:
                _pendingModifier = e.Key; // 单独按修饰键时在松开时录入
                return;
        }
        _pendingModifier = Key.None;
        Assign(button, new KeyBinding(pressed, KeyBinding.Normalize(pressed, e.KeyModifiers)));
    }

    private void OnRecordKeyUp(object? sender, KeyEventArgs e)
    {
        if (_recording is not { } button) return;
        e.Handled = true;
        if (_pendingModifier != Key.None && e.Key == _pendingModifier)
        {
            var key = _pendingModifier;
            _pendingModifier = Key.None;
            Assign(button, new KeyBinding(key, KeyBinding.Normalize(key, e.KeyModifiers)));
        }
    }

    private void Assign(ToggleButton button, KeyBinding key)
    {
        var name = _buttons[button];
        if (KeyCommands.Set(name, key) is { } owner)
        {
            Errors.Add(new Exception($"按键 {key} 已用于命令 {owner}。"), "按键设置");
            return; // 同 vatSys：保持录入状态，换一个键
        }
        button.Content = key.ToString();
        button.IsChecked = false;
    }
}
