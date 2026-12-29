using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace vatsys;

public static partial class Network
{
    private static readonly Dictionary<string, DateTime> contactMe = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>本席正在请求休息；断开后清除。</summary>
    public static bool RequestingBreak { get; private set; }

    public static async Task SetBreakRequestAsync(bool requesting)
    {
        await CanFsd.SendBreakRequestAsync(requesting);
        MMI.HostInvoke(() => { RequestingBreak = requesting; OnlineATCChanged?.Invoke(null, new ATCUpdateEventArgs { UpdatedATC = Me }); });
    }

    private static void InitializeTools()
    {
        CanFsd.BreakRequestChanged += (callsign, on) => MMI.HostInvoke(() =>
        {
            NetworkATC atc;
            lock (controllers) if (!controllers.TryGetValue(callsign, out atc)) return;
            atc.RequestingBreak = on;
            OnlineATCChanged?.Invoke(null, new ATCUpdateEventArgs { UpdatedATC = atc });
        });
        Disconnected += (_, _) => { RequestingBreak = false; contactMe.Clear(); };
    }

    /// <summary>vatSys SendContactMe：私聊请机组联系本席主频率。同一架一分钟内只发一次。</summary>
    public static async Task SendContactMeAsync(string callsign)
    {
        var frequency = PrimaryMHz;
        if (IsObserver) throw new InvalidOperationException("观察员不能发送“联系我”。");
        if (!IsConnected || frequency is < 118m or >= 137m) throw new InvalidOperationException("请先连接网络并选择发射频率。");
        if (contactMe.TryGetValue(callsign, out var at) && DateTime.UtcNow - at < TimeSpan.FromMinutes(1))
            throw new InvalidOperationException("一分钟内已经发过“联系我”。");
        contactMe[callsign] = DateTime.UtcNow;
        try { await SendTextMessageAsync(callsign, "Please contact me on " + frequency.ToString("0.000", CultureInfo.InvariantCulture)); }
        catch { contactMe.Remove(callsign); throw; }
    }

    /// <summary>
    /// SELCAL 编码规范化为 AB-CD；无效时为 null。四个字符各不相同，每对按字母表顺序。
    /// 字符取 SELCAL 32 的范围：A-Z（没有 I、N、O）和 1-9，排在字母后面。
    /// </summary>
    public static string NormalizeSelcal(string code)
    {
        const string tones = "ABCDEFGHJKLMPQRSTUVWXYZ123456789";
        code = (code ?? "").Trim().ToUpperInvariant().Replace("-", "");
        return code.Length == 4 && code.All(tones.Contains) && code.Distinct().Count() == 4
            && tones.IndexOf(code[0]) < tones.IndexOf(code[1]) && tones.IndexOf(code[2]) < tones.IndexOf(code[3])
            ? $"{code[..2]}-{code[2..]}" : null;
    }

    /// <summary>计划备注里的 SEL/ABCD，没有或无效时为 null。</summary>
    public static string SelcalOf(FDP2.FDR fdr) =>
        Regex.Match(fdr?.Remarks ?? "", @"\bSEL/([A-Z0-9]{4})\b", RegexOptions.IgnoreCase) is { Success: true } m ? NormalizeSelcal(m.Groups[1].Value) : null;

    /// <summary>vatSys SendSELCAL：在发射频率上发文字“SELCAL AB-CD”，机组客户端据此响铃。</summary>
    public static Task SendSelcalAsync(string code) => NormalizeSelcal(code) is { } selcal
        ? BroadcastAsync("SELCAL " + selcal) : throw new ArgumentException("SELCAL 编码无效。");
}

public partial class NetworkATC
{
    public bool RequestingBreak { get; set; }
    public Coordinate Position { get; internal set; }
}
