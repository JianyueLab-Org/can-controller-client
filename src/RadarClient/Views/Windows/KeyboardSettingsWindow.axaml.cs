using Avalonia.Controls.Primitives;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 仿 vatSys KeyboardSettingsWindow：每个命令一个按钮，显示当前按键。
/// 左键点按钮进入录入（按下状态），再按一个键（可带 Shift / Ctrl / Alt）即保存；单独按左 / 右 Shift、Ctrl 也可作为按键。
/// 录入中按 Esc（不带修饰键）去除该命令的按键，中键点按钮也可清除（因此 Esc 本身不能作为命令按键）；再点一次或窗口失去激活取消录入。已被其他命令占用时不改并报错（同 vatSys）。
/// “恢复默认”确认后恢复 vatSys 的默认按键。设置保存在 keys.json，立即生效。
/// </summary>
public partial class KeyboardSettingsWindow : Window
{
    private readonly Dictionary<ToggleButton, string> _buttons;
    private ToggleButton? _recording;
    private Key _pendingModifier = Key.None;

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
                if (e.InitialPressMouseButton != MouseButton.Middle) return;
                e.Handled = true;
                Assign(button, KeyBinding.None);
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        InputMethod.SetIsInputMethodEnabled(this, false);
        // 录入状态不随焦点取消（点按钮时窗口激活会把焦点还给别的控件，录入就被立刻取消了），只在窗口失去激活时取消
        Deactivated += (_, _) => { if (_recording is { } b) b.IsChecked = false; };
        AddHandler(KeyDownEvent, OnRecordKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnRecordKeyUp, RoutingStrategies.Tunnel);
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
            button.Focus();
        }
        else if (_recording == button) _recording = null;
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
            case Key.LWin or Key.RWin or Key.LeftAlt or Key.RightAlt:
                Errors.Add(new Exception("不能用 " + e.Key + " 作为命令按键。"), "键盘设置");
                return;
            case Key.LeftShift or Key.RightShift or Key.LeftCtrl or Key.RightCtrl:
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
            Errors.Add(new Exception($"按键 {key} 已用于命令 {owner}。"), "键盘设置");
            return; // 同 vatSys：保持录入状态，换一个键
        }
        button.Content = key.ToString();
        button.IsChecked = false;
    }
}
