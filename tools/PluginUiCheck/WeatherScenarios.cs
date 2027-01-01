using System.Net;
using System.Net.Sockets;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using RadarClient;
using RadarClient.ViewModels;
using RadarClient.Views;
using vatsys;

/// <summary>
/// 机场天气：载入一个真实配置包、连假服务器，用真实鼠标 / 键盘添加、删除机场，右键单击和按住拖动移动位置。
/// 一个进程只能载入一个配置包，所以单独运行：CAN_WEATHER_CHECK=&lt;配置包目录&gt;，截图存到 CAN_WEATHER_SHOTS。
/// </summary>
internal static class WeatherScenarios
{
    public static void Run(string profile)
    {
        var inputs = new List<TextBox>();
        Control.LoadedEvent.AddClassHandler<TextBox>((b, _) => inputs.Add(b));
        var target = Path.Combine(Helpers.GetProfilesFolder(), Path.GetFileName(profile));
        foreach (var file in Directory.EnumerateFiles(profile, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(profile, file);
            if (relative.StartsWith("Plugins") || relative.StartsWith("CanPlugins")) continue; // 只测客户端自己
            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var main = new MainWindow { DataContext = new MainWindowViewModel(), Width = 1200, Height = 800 };
        main.Show();
        Wait(() => vatsys.Profile.Loaded && main.FindControl<AsdView>("Asd")!.DisplayPosition != null, "载入配置包", 60);

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = CanFsd.ConnectAsync(new CanFsdLogin("127.0.0.1", "TEST_TWR", "Test", "10000", 4, 4, 1, 0, 0, 199.998m, ""), "local-test",
            ((IPEndPoint)listener.LocalEndpoint).Port);
        using var peer = listener.AcceptTcpClient();
        using var writer = new StreamWriter(peer.GetStream()) { NewLine = "\r\n", AutoFlush = true };
        using var reader = new StreamReader(peer.GetStream());
        var asked = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _ = Task.Run(() =>
        {
            try
            {
                while (reader.ReadLine() is { } line)
                {
                    if (line.EndsWith(":CAPS")) writer.WriteLine("$CRSERVER:TEST_TWR:CAPS:ATCINFO=1");
                    if (!line.StartsWith("$AX")) continue;
                    var icao = line.Split(':')[3];
                    asked.Enqueue(icao);
                    if (icao == "RKSI") writer.WriteLine("$ARserver:TEST_TWR:METAR:RKSI 040300Z 32008KT 9999 05/M10 Q1024");
                }
            }
            catch (IOException) { }
        });
        Wait(() => Network.IsConnected, "连线", 10);
        var asd = main.FindControl<AsdView>("Asd")!;
        var origin = asd.TranslatePoint(default, main)!.Value;
        Wait(() => asd.ShowWeather, "主窗口打开天气", 5); // 每秒一次的定时器
        var s = ClientSettings.Current;
        Point Top(double x, double y) => origin + new Point(s.WeatherX + x, s.WeatherY + y);
        double row = 0;

        // 列表最下面的 +：点开输入框，无效的不收，回车添加
        foreach (var icao in new[] { "RKSI", "VHHH" })
        {
            Frame(main);
            int count = RangeWeather.Lines.Count;
            var rect = WeatherRect(asd);
            row = rect.Height / (count + 1);
            Click(main, origin + new Point(rect.X + 5, rect.Bottom - row / 2), MouseButton.Left);
            TextBox? box = null;
            Wait(() => (box = inputs.LastOrDefault(b => b.PlaceholderText == "ICAO" && b.IsEffectivelyVisible && TopLevel.GetTopLevel(b) != null)) != null, "点 + 打开输入框", 5);
            var root = TopLevel.GetTopLevel(box)!;
            box!.Focus();
            box.Text = "X";
            root.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Assert(!s.WeatherAdded.Contains("X"), "不足四位不添加");
            box.Text = icao.ToLowerInvariant();
            root.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Dispatcher.UIThread.RunJobs();
            Assert(s.WeatherAdded.Contains(icao) && RangeWeather.Lines.Any(l => l.StartsWith(icao)), "添加后马上列出 " + icao);
        }
        Wait(() => RangeWeather.Lines.Contains("RKSI 32008KT Q1024"), "新加的机场优先取天气", 25);
        Frame(main);

        // 鼠标移到一行上出现 ×，左键点它删除这一个
        var area = WeatherRect(asd);
        int index = RangeWeather.Lines.ToList().FindIndex(l => l.StartsWith("VHHH"));
        row = area.Height / (RangeWeather.Lines.Count + 1);
        var line = origin + new Point(area.X + 10, area.Y + (index + 0.5) * row);
        main.MouseMove(line);
        Frame(main);
        Shot(main, "weather");
        Click(main, line, MouseButton.Left);
        Assert(RangeWeather.Lines.Any(l => l.StartsWith("VHHH")), "点文字不删除");
        Click(main, origin + new Point(area.Right - row / 2, area.Y + (index + 0.5) * row), MouseButton.Left);
        Assert(!RangeWeather.Lines.Any(l => l.StartsWith("VHHH")) && RangeWeather.Lines.Any(l => l.StartsWith("RKSI")) && s.WeatherHidden.Contains("VHHH"), "只删除这一个机场");

        // 右键单击拿起、移动、再按右键放下；中键取消；按住右键拖动仍可用
        Frame(main);
        Click(main, Top(10, 10), MouseButton.Right);
        main.MouseMove(Top(10, 10) + new Point(200, 150));
        Assert((s.WeatherX, s.WeatherY) == (208, 158), $"右键单击后跟随鼠标 {s.WeatherX},{s.WeatherY}");
        Click(main, Top(10, 10), MouseButton.Right);
        main.MouseMove(origin + new Point(600, 500));
        Assert((s.WeatherX, s.WeatherY) == (208, 158), "再按右键放下");
        Frame(main);
        Click(main, Top(10, 10), MouseButton.Right);
        main.MouseMove(origin + new Point(500, 400));
        Click(main, origin + new Point(500, 400), MouseButton.Middle);
        Assert((s.WeatherX, s.WeatherY) == (208, 158), "中键取消");
        Frame(main);
        var from = Top(10, 10);
        main.MouseDown(from, MouseButton.Right);
        main.MouseMove(from + new Point(50, 40), RawInputModifiers.RightMouseButton);
        main.MouseUp(from + new Point(50, 40), MouseButton.Right);
        main.MouseMove(origin + new Point(700, 300));
        Assert((s.WeatherX, s.WeatherY) == (258, 198), $"按住右键拖动 {s.WeatherX},{s.WeatherY}");
        Console.WriteLine("机场天气：添加、删除、移动验证通过。");
        Environment.Exit(0);
    }

    private static Rect WeatherRect(AsdView asd) => (Rect)typeof(AsdView).GetField("_weatherRect",
        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(asd)!;

    private static void Click(MainWindow w, Point at, MouseButton button)
    {
        w.MouseMove(at);
        w.MouseDown(at, button);
        w.MouseUp(at, button);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Frame(MainWindow main)
    {
        main.FindControl<AsdView>("Asd")!.InvalidateVisual();
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Shot(MainWindow main, string name)
    {
        if (Environment.GetEnvironmentVariable("CAN_WEATHER_SHOTS") is { Length: > 0 } folder)
            main.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }

    private static void Wait(Func<bool> done, string name, int seconds)
    {
        for (var end = DateTime.UtcNow.AddSeconds(seconds); !done();)
        {
            // RunJobs 不触发定时器，要真正跑一小段消息循环
            using (var slice = new CancellationTokenSource(30)) Dispatcher.UIThread.MainLoop(slice.Token);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (DateTime.UtcNow > end) throw new Exception("超时：" + name);
        }
    }

    private static void Assert(bool ok, string name) { if (!ok) throw new Exception("失败：" + name); }
}
