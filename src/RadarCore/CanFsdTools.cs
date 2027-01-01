using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace vatsys;

public static partial class CanFsd
{
    /// <summary>附近的席位请求休息（true）或取消。</summary>
    public static event Action<string, bool> BreakRequestChanged;
    /// <summary>收到别的席位的 ATIS（管制员信息）全部各行。</summary>
    public static event Action<string, string[]> AtisReceived;

    /// <summary>请求休息 / 取消（$CQ我:@94835:BY / HI），附近的席位都能看到。</summary>
    public static Task SendBreakRequestAsync(bool requesting)
    {
        if (Forward("break", requesting ? "BY" : "HI") is { } forwarded) return forwarded;
        var session = ConnectedController();
        return session.SendAsync($"$CQ{session.Login.Callsign}:@94835:{(requesting ? "BY" : "HI")}", session.End.Token);
    }

    /// <summary>查询某席位的 ATIS（$CQ我:呼号:ATIS），回答逐行到达，见 <see cref="AtisReceived"/>。</summary>
    public static Task RequestAtisAsync(string callsign)
    {
        callsign = (callsign ?? "").Trim().ToUpperInvariant();
        if (!ValidCallsign(callsign)) throw new ArgumentException("呼号无效。");
        if (Forward("atis", callsign) is { } forwarded) return forwarded;
        var session = Connected();
        lock (session.AtisLines) session.AtisLines[callsign] = new();
        return session.SendAsync($"$CQ{session.Login.Callsign}:{callsign}:ATIS", session.End.Token);
    }

    /// <summary>踢出（$!!我:呼号:原因），服务器也会检查监督员等级，并回一条系统消息。</summary>
    public static Task SendKillAsync(string callsign, string reason)
    {
        if (Forward("kill", callsign ?? "", reason ?? "") is { } forwarded) return forwarded;
        var session = Connected();
        if (session.Login.Rating < 11) throw new InvalidOperationException("需要监督员等级。");
        if (!ValidCallsign(callsign)) throw new ArgumentException("呼号无效。");
        reason = string.Join(" ", new string((reason ?? "").Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (reason.Length == 0) throw new ArgumentException("请填写踢出原因。");
        return session.SendAsync($"$!!{session.Login.Callsign}:{callsign}:{reason}", session.End.Token);
    }

    private sealed partial class Session
    {
        internal readonly Dictionary<string, List<string>> AtisLines = new();

        /// <summary>$CR席位:我:ATIS:T:一行 / ATIS:E:行数。没有问过的不收。</summary>
        private void ReceiveAtis(string from, string body)
        {
            if (body.Length < 6 || !body.StartsWith("ATIS:", StringComparison.Ordinal)) return;
            string[] done = null;
            lock (AtisLines)
            {
                if (!AtisLines.TryGetValue(from, out var lines)) return;
                string text = body.Length > 7 ? body[7..] : "";
                if (body[5] == 'T' && lines.Count < 100) lines.Add(text);
                else if (body[5] == 'E') { done = lines.ToArray(); AtisLines.Remove(from); }
            }
            if (done != null) AtisReceived?.Invoke(from, done);
        }
    }
}
