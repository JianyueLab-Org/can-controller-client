using RadarClient.Extensions;
using Avalonia.Controls;
using Avalonia.Threading;
using vatsys;

namespace RadarClient.Views.Windows;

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
    private string? _credentialProblem;
    // 系统凭据库读失败后本进程不再重试（Linux 上每次可能卡到 10 秒超时）；保存成功后清除
    private static bool _credentialReadFailed;

    public ConnectWindow()
    {
        InitializeComponent();
        positionDropDown.ItemsSource = Facilities;
        ratingDropDown.ItemsSource = Ratings;

        // 正在建连时也要显示本次选择，允许关掉窗口后从菜单重新打开。
        var session = CanFsd.State == CanFsdState.Disconnected ? null : CanFsd.Current;
        RealNameField.Text = session?.RealName ?? _saved.RealName;
        IDField.Text = session?.Cid ?? _saved.Cid;
        ratingDropDown.SelectedIndex = Math.Clamp((session?.Rating ?? _saved.Rating) - 1, 0, Ratings.Length - 1);
        SetServers(_directory ?? ServerDirectory.Fallback, session?.Host ?? _saved.Host, session != null ? null : _saved.Port);
        _ = LoadServersAsync();
        ConfigureCallsigns(session, opening: true);
        RememberPasswordBox.IsChecked = _saved.RememberPassword;
        if (_saved.RememberPassword) LoadRememberedPassword();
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
        IDField.TextChanged += (_, _) => Edited();
        PasswordField.TextChanged += (_, _) => Edited();
        RememberPasswordBox.IsCheckedChanged += (_, _) =>
        {
            if (_configuring) return;
            // 取消勾选立即从系统凭据库删掉；勾选要等下次连接时才保存
            if (RememberPasswordBox.IsChecked != true) StoreRememberedPassword(null);
            _saved = _saved with { RememberPassword = RememberPasswordBox.IsChecked == true };
            _saveFailed = !_saved.TrySave();
            Edited();
        };
        serverDropDown.SelectionChanged += (_, _) => Edited();
        ratingDropDown.SelectionChanged += (_, _) => Edited();
        ConnectButton.Click += async (_, _) => await ConnectOrDisconnectAsync();
        MMI.PrimePositonChanged += OnPositionChanged;
        CanFsd.StateChanged += OnStateChanged;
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
        var items = list.ToList();
        FsdServer? Match() => items.FirstOrDefault(s => string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase) && (port == null || s.Port == port))
            ?? items.FirstOrDefault(s => string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase));
        var selected = Match();
        if (selected == null && !string.IsNullOrEmpty(host))
        {
            selected = ServerDirectory.Fallback.FirstOrDefault(s => string.Equals(s.Host, host, StringComparison.OrdinalIgnoreCase))
                ?? new FsdServer("上次使用的服务器", host, port ?? 6809);
            items.Add(selected);
        }
        serverDropDown.ItemsSource = items;
        serverDropDown.SelectedItem = selected ?? items.FirstOrDefault();
    }

    private CanFsdLogin ReadLogin()
    {
        var centre = MMI.MainASDCentre;
        var frequency = 199.998m; // 上线时未开频（vatSys 同样显示 199.998），在 VSCS 上点“发射”后才有主频率
        return new CanFsdLogin((serverDropDown.SelectedItem as FsdServer)?.Host ?? "", Callsign,
            RealNameField.Text?.Trim() ?? "", IDField.Text?.Trim() ?? "", ratingDropDown.SelectedIndex + 1,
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
        CallsignComboField.IsEnabled = RealNameField.IsEnabled = IDField.IsEnabled = PasswordField.IsEnabled =
            RememberPasswordBox.IsEnabled = serverDropDown.IsEnabled = positionDropDown.IsEnabled = ratingDropDown.IsEnabled = offline;
        rangeDropDown.IsEnabled = CNTInfo.IsEnabled = state != CanFsdState.Connecting;
        var problem = offline ? CanFsd.ValidateLogin(ReadLogin(), PasswordField.Text ?? "") : null;
        ConnectButton.Content = state switch
        {
            CanFsdState.Connecting => "取消连接", CanFsdState.Connected => "断开连接", _ => "连接"
        };
        ConnectButton.IsEnabled = !offline || problem is null;
        ErrorLabel.Text = offline && !_showSessionStatus ? problem : CanFsd.Status;
        if (_saveFailed) ErrorLabel.Text += "（未能保存连接选项）";
        if (_credentialProblem != null) ErrorLabel.Text += $"（{_credentialProblem}）";
    }

    private async Task ConnectOrDisconnectAsync()
    {
        _showSessionStatus = true;
        if (CanFsd.State != CanFsdState.Disconnected)
        {
            if (CanFsd.State == CanFsdState.Connected && CanFsd.Current is { } current) Save(current);
            await CanFsd.DisconnectAsync();
            return;
        }
        var login = ReadLogin();
        string password = PasswordField.Text ?? "";
        if (CanFsd.ValidateLogin(login, password) is { } problem)
        {
            ErrorLabel.Text = problem;
            return;
        }
        Account.Privacy.Protect(login.Cid, password, login.RealName, login.Callsign);
        _configuring = true;
        CallsignComboField.Text = login.Callsign;
        _configuring = false;
        StoreRememberedPassword(RememberPasswordBox.IsChecked == true ? password : null);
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
            RememberPasswordBox.IsChecked == true);
        _saveFailed = !_saved.TrySave();
    }

    private void LoadRememberedPassword()
    {
        if (!_credentialReadFailed)
        {
            try
            {
                if (CredentialStore.Read() is { } password) PasswordField.Text = password;
                else RememberPasswordBox.IsChecked = false; // 没存过，或是别的电脑 / 别的用户存的，已作废
                return;
            }
            catch (IOException) { _credentialReadFailed = true; }
        }
        RememberPasswordBox.IsChecked = false;
        _credentialProblem = "系统凭据库不可用，请重新输入密码";
    }

    /// <summary>null 表示删除。凭据库不可用时不保存，也不退回明文。</summary>
    private void StoreRememberedPassword(string? password)
    {
        try
        {
            CredentialStore.Save(password);
            _credentialProblem = null;
            _credentialReadFailed = false;
        }
        catch (IOException)
        {
            _credentialProblem = password is null ? "未能删除已记住的密码" : "系统凭据库不可用，密码未保存";
            if (password is null) return;
            _configuring = true;
            RememberPasswordBox.IsChecked = false;
            _configuring = false;
        }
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
        if (CanFsd.State == CanFsdState.Connected && CanFsd.Current is { } current) Save(current);
        PasswordField.Text = "";
        base.OnClosed(e);
    }
}
