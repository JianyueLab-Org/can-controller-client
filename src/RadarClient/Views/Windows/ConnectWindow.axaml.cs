using RadarClient.Account;
using RadarClient.Extensions;
using Avalonia.Controls;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

/// <summary>
/// 连接到网络（FSD）。不填账号密码：始终用启动时登录的 CID 和密码（<see cref="CanAccount"/>，只在内存里），“重新登录…”可换。
/// </summary>
public partial class ConnectWindow : Window
{
    // 服务器列表从 CAN API 取（ServerDirectory），取到前和取不到时用内置列表；上次用的服务器不在列表里时保留在末尾。
    private static IReadOnlyList<FsdServer>? _directory;
    // 顺序对应 FSD 的席位类型 0～6、等级 1～12。
    private static readonly string[] Facilities = [
        "观察员（OBS）", "飞行服务（FSS）", "放行（DEL）", "地面（GND）",
        "塔台（TWR）", "进近（APP）", "区域（CTR）"
    ];
    private static readonly string[] Ratings = ["OBS", "S1", "S2", "S3", "C1", "C2", "C3", "I1", "I2", "I3", "SUP", "ADM"];
    private static readonly int[][] Ranges = [
        [10, 50, 100, 150, 200, 250, 300], [10, 100, 250, 500, 750, 1000, 1250, 1500],
        [5, 10, 15, 20], [5, 10, 15, 20], [10, 20, 30, 40, 50], [10, 25, 50, 100, 150],
        [10, 100, 200, 300, 400, 500, 600]
    ];

    private ConnectPreferences _saved = ConnectPreferences.Load();
    private string[] _profileCallsigns = [];
    private bool _configuring = true;
    private bool _closed;
    private bool _showSessionStatus;
    private bool _saveFailed;

    public ConnectWindow()
    {
        InitializeComponent();
        positionDropDown.ItemsSource = Facilities;
        ratingDropDown.ItemsSource = Ratings;

        // 正在建连时也要显示本次选择，允许关掉窗口后从菜单重新打开。
        var session = CanFsd.State == CanFsdState.Disconnected ? null : CanFsd.Current;
        RealNameField.Text = session?.RealName ?? _saved.RealName;
        ShowAccount();
        ratingDropDown.SelectedIndex = Math.Clamp((session?.Rating ?? _saved.Rating) - 1, 0, Ratings.Length - 1);
        SetServers(_directory ?? ServerDirectory.Fallback, session?.Host ?? _saved.Host, session != null ? null : _saved.Port);
        _ = LoadServersAsync();
        ConfigureCallsigns(session, opening: true);
        _configuring = false;

        CallsignComboField.TemplateApplied += (_, e) =>
        {
            if (e.NameScope.Find<TextBox>("PART_EditableTextBox") is not { } editor) return;
            editor.MaxLength = 12;
            editor.TextChanged += (_, _) =>
            {
                var value = editor.Text ?? "";
                var upper = value.ToUpperInvariant();
                if (upper == value) return;
                int caret = editor.CaretIndex;
                editor.Text = upper;
                editor.CaretIndex = Math.Min(caret, upper.Length);
            };
        };
        CallsignComboField.PropertyChanged += (_, e) =>
        {
            if (e.Property != ComboBox.TextProperty || _configuring || CanFsd.State != CanFsdState.Disconnected) return;
            _configuring = true;
            ConfigurePosition(Callsign, null, null);
            CNTInfo.Text = DefaultInfo(Callsign);
            _configuring = false;
            Edited();
        };
        positionDropDown.SelectionChanged += (_, _) =>
        {
            if (_configuring || positionDropDown.SelectedIndex < 0) return;
            SetRange(null);
            Edited();
        };
        rangeDropDown.SelectionChanged += (_, _) =>
        {
            if (_configuring || rangeDropDown.SelectedItem is not int range) return;
            if (CanFsd.State == CanFsdState.Connected && CanFsd.Current is { } current)
                CanFsd.UpdatePosition(range, current.Latitude, current.Longitude, current.Frequency);
            Edited();
        };
        CNTInfo.TextChanged += (_, _) =>
        {
            if (_configuring) return;
            if (CanFsd.State == CanFsdState.Connected)
            {
                try { CanFsd.UpdateControllerInfo(CNTInfo.Text ?? ""); }
                catch (ArgumentException ex) { ErrorLabel.Text = ex.Message; return; }
            }
            Edited();
        };
        RealNameField.TextChanged += (_, _) => Edited();
        SignInButton.Click += async (_, _) => await SignInAgainAsync();
        JoinButton.Click += async (_, _) =>
        {
            if (await CanFsd.JoinLocalAsync(manual: true) || _closed || CanFsd.State != CanFsdState.Disconnected) return;
            RefreshState();
            ErrorLabel.Text = "没能加入本机的连接，那个客户端可能已经断开。";
        };
        serverDropDown.SelectionChanged += (_, _) => Edited();
        ratingDropDown.SelectionChanged += (_, _) => Edited();
        ConnectButton.Click += async (_, _) => await ConnectOrDisconnectAsync();
        MMI.PrimePositonChanged += OnPositionChanged;
        CanFsd.StateChanged += OnStateChanged;
        ConnectPreferences.Changed += OnPreferencesChanged;
        _showSessionStatus = session != null;
        RefreshState();
    }

    private string Callsign => CallsignComboField.Text?.Trim().ToUpperInvariant() ?? "";

    private void ConfigureCallsigns(CanFsdLogin? session, bool opening)
    {
        var position = MMI.PrimePosition;
        _profileCallsigns = position is null ? [] : position.Sectors.Select(s => s.Callsign)
            .Concat(position.ControllerInfo.Select(c => c.Callsign))
            .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var samePosition = _saved.Profile == vatsys.Profile.DatasetPath && _saved.Position == position?.Name;
        var reuse = opening && samePosition && !string.IsNullOrEmpty(_saved.Callsign);
        var callsign = session?.Callsign ?? (reuse ? _saved.Callsign : _profileCallsigns.FirstOrDefault() ?? _saved.Callsign);
        CallsignComboField.ItemsSource = _profileCallsigns.Append(_saved.Callsign).Append(callsign)
            .Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        CallsignComboField.Text = callsign;
        ConfigurePosition(callsign, session?.Facility ?? (reuse ? _saved.Facility : null),
            session?.Range ?? (reuse ? _saved.Range : null));
        CNTInfo.Text = session?.ControllerInfo ?? DefaultInfo(callsign);
    }

    private void ConfigurePosition(string callsign, int? facility, int? range)
    {
        // vatSys ParseFacility 还支持非常规后缀，未识别的呼号从观察员开始。
        int suffix = callsign.LastIndexOf('_');
        positionDropDown.SelectedIndex = facility is >= 0 and < 7 ? facility.Value :
            (suffix < 0 ? "" : callsign[(suffix + 1)..].ToUpperInvariant()) switch
            {
                "FSS" => 1, "DEL" => 2, "GND" or "RMP" => 3, "TWR" or "AFIS" => 4,
                "APP" or "DEP" => 5, "CTR" or "FIS" or "TMU" or "FMP" or "RDO" => 6, _ => 0
            };
        SetRange(range);
    }

    private void SetRange(int? preferred)
    {
        var ranges = Ranges[positionDropDown.SelectedIndex];
        if (preferred is null && _profileCallsigns.Contains(Callsign, StringComparer.OrdinalIgnoreCase)
            && MMI.PrimePosition?.VisibilityRange > 0)
            preferred = MMI.PrimePosition.VisibilityRange;
        rangeDropDown.ItemsSource = ranges;
        // vatSys 距离相同取较大选项。未设置范围时取倒数第三个选项。
        rangeDropDown.SelectedItem = preferred is > 0
            ? ranges.Reverse().MinBy(r => Math.Abs((long)r - preferred.Value)) : ranges[^3];
    }

    private string DefaultInfo(string callsign)
    {
        var info = MMI.PrimePosition?.ControllerInfo;
        if (string.Equals(_saved.Callsign, callsign, StringComparison.OrdinalIgnoreCase)
            && _saved.Profile == vatsys.Profile.DatasetPath && _saved.Position == MMI.PrimePosition?.Name)
            return _saved.ControllerInfo;
        var definition = info?.FirstOrDefault(i => string.Equals(i.Callsign, callsign, StringComparison.OrdinalIgnoreCase))
            ?? info?.FirstOrDefault(i => string.IsNullOrEmpty(i.Callsign));
        return definition == null ? "" : string.Join(Environment.NewLine, definition.Lines);
    }

    private async Task LoadServersAsync()
    {
        var list = await ServerDirectory.FetchFsdAsync();
        if (list == null) return;
        _directory = list;
        Dispatcher.UIThread.Post(() =>
        {
            if (_closed) return;
            var current = serverDropDown.SelectedItem as FsdServer;
            bool was = _configuring;
            _configuring = true;
            SetServers(list, current?.Host ?? _saved.Host, current?.Port ?? _saved.Port);
            _configuring = was;
        });
    }

    private void SetServers(IReadOnlyList<FsdServer> list, string host, int? port)
    {
        var (items, selected) = ServerDirectory.Choices(list, host, port);
        serverDropDown.ItemsSource = items;
        serverDropDown.SelectedItem = selected;
    }

    private CanFsdLogin ReadLogin()
    {
        var centre = MMI.MainASDCentre;
        var frequency = 199.998m; // 上线时未开频（vatSys 同样显示 199.998），在 VSCS 上点“发射”后才有主频率
        return new CanFsdLogin((serverDropDown.SelectedItem as FsdServer)?.Host ?? "", Callsign,
            RealNameField.Text?.Trim() ?? "", CanAccount.CurrentCid ?? "", ratingDropDown.SelectedIndex + 1,
            positionDropDown.SelectedIndex, rangeDropDown.SelectedItem as int? ?? 0, centre.Latitude,
            centre.Longitude, frequency, CNTInfo.Text ?? "");
    }

    private void Edited()
    {
        if (_configuring || _closed) return;
        if (CanFsd.State == CanFsdState.Disconnected) _showSessionStatus = false;
        RefreshState();
    }

    private void RefreshState()
    {
        var state = CanFsd.State;
        var offline = state == CanFsdState.Disconnected;
        CallsignComboField.IsEnabled = RealNameField.IsEnabled = SignInButton.IsEnabled =
            serverDropDown.IsEnabled = positionDropDown.IsEnabled = ratingDropDown.IsEnabled = offline;
        rangeDropDown.IsEnabled = CNTInfo.IsEnabled = state != CanFsdState.Connecting && !CanFsd.IsLinked;
        JoinButton.IsVisible = offline && CanFsd.LocalAvailable;
        var problem = !offline ? null : CanAccount.Password is not { } password ? "尚未登录，请先按“重新登录…”。"
            : CanFsd.ValidateLogin(ReadLogin(), password);
        ConnectButton.Content = state switch
        {
            CanFsdState.Connecting => "取消连接", CanFsdState.Connected => "断开连接", _ => "连接"
        };
        ConnectButton.IsEnabled = !offline || problem is null;
        ErrorLabel.Text = offline && !_showSessionStatus ? problem : CanFsd.Status;
        if (_saveFailed) ErrorLabel.Text += "（未能保存连接选项）";
    }

    private async Task ConnectOrDisconnectAsync()
    {
        if (CanFsd.State == CanFsdState.Connected && !CanFsd.IsLinked && ClientSettings.Current.ConfirmDisconnect
            && !await GenericConfirmationWindow.Show(this, "断开连接", "确定要断开与网络的连接吗？")) return;
        _showSessionStatus = true;
        if (CanFsd.State != CanFsdState.Disconnected)
        {
            SaveOnline();
            await CanFsd.DisconnectAsync();
            return;
        }
        var login = ReadLogin();
        if (CanAccount.Password is not { } password) { RefreshState(); return; }
        if (CanFsd.ValidateLogin(login, password) is { } problem)
        {
            ErrorLabel.Text = problem;
            return;
        }
        Privacy.Protect(login.RealName, login.Callsign);
        _configuring = true;
        CallsignComboField.Text = login.Callsign;
        _configuring = false;
        Save(login);
        // 语音服务器用同一个 CAN 账号；只留在内存里
        Voice.VoiceEngine.Instance.SetCredentials(login.Cid, password);
        try { await CanFsd.ConnectAsync(login, password, (serverDropDown.SelectedItem as FsdServer)?.Port ?? 6809); }
        catch (InvalidOperationException) { RefreshState(); }
    }

    private void Save(CanFsdLogin login)
    {
        _saved = new ConnectPreferences(login.Host, login.Callsign, login.RealName, login.Cid, login.Rating,
            login.Facility, login.Range, login.ControllerInfo, vatsys.Profile.DatasetPath, MMI.PrimePosition?.Name,
            serverDropDown.SelectedItem is FsdServer server && server.Host == login.Host ? server.Port : _saved.Port,
            _saved.RememberPassword);
        _saveFailed = !_saved.TrySave();
    }

    /// <summary>在线时只有范围和管制员信息能改；服务器、姓名可能刚在常规设置里改过，不覆盖。</summary>
    private void SaveOnline()
    {
        if (CanFsd.State != CanFsdState.Connected || CanFsd.IsLinked || CanFsd.Current is not { } current) return;
        _saved = ConnectPreferences.Load() with { Range = current.Range, ControllerInfo = current.ControllerInfo };
        _saveFailed = !_saved.TrySave();
    }

    /// <summary>密码输错或换账号：重新打开登录窗口，新的密码同样只留在本次运行的内存里。</summary>
    private async Task SignInAgainAsync()
    {
        var login = new LoginWindow { ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        login.SignedIn += login.Close;
        await login.ShowDialog(this);
        if (_closed) return;
        ShowAccount();
        Edited();
    }

    private void ShowAccount() => AccountLabel.Text = CanAccount.Password == null
        ? "未登录" : $"{CanAccount.CurrentCid}（使用启动时登录的密码）";

    /// <summary>常规设置里改了姓名或服务器。</summary>
    private void OnPreferencesChanged()
    {
        if (_closed || CanFsd.State != CanFsdState.Disconnected) return;
        var saved = ConnectPreferences.Load();
        _saved = _saved with { RealName = saved.RealName, Host = saved.Host, Port = saved.Port };
        _configuring = true;
        RealNameField.Text = saved.RealName;
        SetServers(_directory ?? ServerDirectory.Fallback, saved.Host, saved.Port);
        _configuring = false;
        Edited();
    }

    private void OnStateChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (_closed) return;
        _showSessionStatus = true;
        RefreshState();
    });

    private void OnPositionChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_closed || CanFsd.State != CanFsdState.Disconnected) return;
        _configuring = true;
        ConfigureCallsigns(null, opening: false);
        _configuring = false;
        Edited();
    });

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        MMI.PrimePositonChanged -= OnPositionChanged;
        CanFsd.StateChanged -= OnStateChanged;
        ConnectPreferences.Changed -= OnPreferencesChanged;
        SaveOnline();
        base.OnClosed(e);
    }
}
