using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RadarClient;
using RadarClient.Views;
using RadarClient.Views.Windows;
using KeyBinding = RadarClient.KeyBinding;

/// <summary>设置 → 按键：用真实鼠标 / 键盘输入录入，再在雷达上触发。</summary>
internal static class KeyBindingScenarios
{
    public static void Run(MainWindow main)
    {
        KeyCommands.Reset();
        var window = new KeyboardSettingsWindow();
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Click(window, "store", MouseButton.Left);
            Assert(Button(window, "store").IsChecked == true, "左键进入录入");
            Click(window, "store", MouseButton.XButton1);
            Assert(KeyCommands.Get("Store") == KeyBinding.FromMouse(MouseButton.XButton1, KeyModifiers.None), "录入侧键");
            Assert(Button(window, "store") is { IsChecked: false, Content: "鼠标侧键 1" }, "录入后显示并退出录入");

            Click(window, "ptt3", MouseButton.Left);
            Click(window, "ptt3", MouseButton.Middle);
            Assert(KeyCommands.Get("PTT3").Mouse == MouseButton.Middle, "录入时中键是按键，不是清除");
            Click(window, "ptt3", MouseButton.Middle);
            Assert(KeyCommands.Get("PTT3") == KeyBinding.None, "未录入时中键清除");

            var find = KeyCommands.Get("Find");
            Click(window, "find", MouseButton.Left);
            Click(window, "find", MouseButton.Right);
            Assert(KeyCommands.Get("Find") == find && Button(window, "find").IsChecked == true, "单独右键不可用，保持录入");
            Click(window, "find", MouseButton.XButton1);
            Assert(KeyCommands.Get("Find") == find, "已占用的侧键不可重复使用");
            Click(window, "find", MouseButton.Left, RawInputModifiers.Control);
            Assert(KeyCommands.Get("Find") == KeyBinding.FromMouse(MouseButton.Left, KeyModifiers.Control), "录入 Ctrl + 左键");

            Click(window, "ptt4", MouseButton.Left);
            window.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
            window.KeyRelease(Key.LeftAlt, RawInputModifiers.None, PhysicalKey.AltLeft, null);
            Assert(KeyCommands.Get("PTT4") == new KeyBinding(Key.LeftAlt, KeyModifiers.None), "语音按键录入单独 Alt");
        }
        finally { window.Close(); }

        foreach (var name in new[] { "Store", "Find", "PTT4", "Accept" })
            Assert(KeyBinding.Parse(KeyCommands.Get(name).Serialize()) == KeyCommands.Get(name), "保存格式往返 " + name);

        var asd = main.FindControl<AsdView>("Asd")!;
        string? status = null;
        void OnStatus(object? _, string s) => status = s;
        asd.StatusChanged += OnStatus;
        try
        {
            Dispatcher.UIThread.RunJobs();
            var at = asd.TranslatePoint(new Point(asd.Bounds.Width / 2, asd.Bounds.Height / 2), main)!.Value;
            main.MouseDown(at, MouseButton.XButton2);
            main.MouseUp(at, MouseButton.XButton2);
            Assert(status == null, "未绑定的侧键无动作");
            main.MouseDown(at, MouseButton.XButton1);
            main.MouseUp(at, MouseButton.XButton1);
            Assert(status == "STO", "雷达上按侧键执行存储");
        }
        finally { asd.StatusChanged -= OnStatus; KeyCommands.Reset(); }
        var scale = main.FindControl<MenuItem>("ScaleMenu")!;
        void ClickScale() => scale.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        Assert(scale.IsChecked && vatsys.MMI.ScaleMarker, "比例尺默认显示");
        ClickScale();
        Assert(!scale.IsChecked && !vatsys.MMI.ScaleMarker && !ClientSettings.Current.ShowScaleMarker, "关闭比例尺");
        ClickScale();
        Assert(scale.IsChecked && vatsys.MMI.ScaleMarker, "重新打开比例尺");
        Console.WriteLine("按键设置：鼠标 / 键盘录入与雷达触发验证通过。");
    }

    private static ToggleButton Button(Window w, string name) => w.FindControl<ToggleButton>(name + "ToggleButton")!;

    private static void Click(Window w, string name, MouseButton button, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var b = Button(w, name);
        var at = b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), w)!.Value;
        w.MouseMove(at, modifiers);
        w.MouseDown(at, button, modifiers);
        w.MouseUp(at, button, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Assert(bool ok, string name) { if (!ok) throw new Exception("失败：" + name); }
}
