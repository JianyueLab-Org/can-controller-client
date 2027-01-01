using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace vatsys;

public static partial class CanFsd
{
    private static string ErrorMessage(string packet)
    {
        var fields = packet.Split(':', 5);
        if (fields.Length == 5)
        {
            if (fields[4].StartsWith("Another controller is tracking ", StringComparison.Ordinal)) return "该航班已由其他席位跟踪。";
            if (fields[4].StartsWith("You are not tracking ", StringComparison.Ordinal)) return "本席没有跟踪该航班。";
            if (fields[4].StartsWith("No handoff for ", StringComparison.Ordinal)) return "该航班当前没有涉及本席的移交。";
        }
        return (fields.Length > 2 ? fields[2].TrimStart('0') : "") switch
        {
            "1" => "呼号已被占用",
            "2" => "服务器拒绝了此呼号",
            "3" => "已经登录",
            "4" => "FSD 报文格式错误",
            "5" => "发送呼号与登录呼号不符",
            "6" => "账号或密码错误",
            "7" => "找不到指定呼号",
            "8" => "该航班没有飞行计划",
            "9" => "找不到天气资料",
            "10" => "服务器不支持本协议版本",
            "11" => "所选等级超过账号权限",
            "12" => "服务器暂时无法接受新连接",
            "13" => "账号暂时无法登录",
            "14" => "当前席位无权执行此操作",
            "15" => "账号无权登录所选席位",
            "16" => "服务器拒绝此客户端",
            "17" => "服务器认证超时",
            _ => "FSD 服务器报错"
        };
    }

    private sealed partial class Session
    {
        private async Task HandleAsync(string line, CancellationToken token)
        {
            if (HandleTrackPacket(line)) return;
            if (line[0] == '@')
            {
                var pilot = ParsePilot(line);
                if (pilot == null) return;
                PilotUpdated?.Invoke(pilot);
                if (knownPlans.TryAdd(pilot.Callsign, false)) planRequests.Writer.TryWrite(pilot.Callsign);
                return;
            }
            if (line[0] == '%')
            {
                var atc = ParseController(line);
                if (atc != null && atc.Callsign != Login.Callsign) ControllerUpdated?.Invoke(atc);
                return;
            }
            if (line.Length < 4) return;
            string type = line[..3];
            if (type == "$FP" || type == "$AM")
            {
                RememberPlan(line, type == "$AM");
                var plan = ParsePlan(line, type == "$AM");
                if (plan != null)
                {
                    knownPlans[plan.Callsign] = true;
                    FlightPlanReceived?.Invoke(plan);
                }
                return;
            }
            string[] fields = line[3..].Split(':', 3);
            string from = fields[0];
            switch (type)
            {
                case "#DP" when ValidCallsign(from):
                    knownPlans.TryRemove(from, out _);
                    PilotRemoved?.Invoke(from);
                    break;
                case "#DA" when ValidCallsign(from):
                    ControllerRemoved?.Invoke(from);
                    break;
                case "#TM" when fields.Length == 3:
                    TextReceived?.Invoke(from, fields[1], fields[2]);
                    break;
                case "$ER":
                    // 没有飞行计划（$ER 8）不提示（用户要求）：多半是自动查询；手动查询由飞行计划窗口自己报
                    if (line.Split(':', 4) is { Length: > 2 } e && e[2].TrimStart('0') == "8") break;
                    if (IgnoreError?.Invoke(line) == true) break;
                    TextReceived?.Invoke("SERVER", Login.Callsign, ErrorMessage(line));
                    break;
                case "$PI" when fields.Length == 3 && fields[1] == Login.Callsign && ValidSource(from):
                    if (fields[2].Length <= 128 && ValidField(fields[2]))
                        await SendAsync($"$PO{Login.Callsign}:{from}:{fields[2]}", token).ConfigureAwait(false);
                    break;
                case "$AR" when fields.Length == 3 && fields[1] == Login.Callsign && fields[2].StartsWith("METAR:", StringComparison.Ordinal):
                    ReceiveMetar(fields[2][6..]);
                    break;
                case "$CQ" when fields.Length == 3 && fields[1] == "@94835" && fields[2] is "BY" or "HI" && ValidCallsign(from):
                    BreakRequestChanged?.Invoke(from, fields[2] == "BY");
                    break;
                case "$CR" when fields.Length == 3 && fields[1] == Login.Callsign && ValidCallsign(from):
                    ReceiveAtis(from, fields[2]);
                    break;
                case "$CQ" when fields.Length == 3 && fields[1] == Login.Callsign && ValidSource(from):
                    await AnswerQueryAsync(from, fields[2], token).ConfigureAwait(false);
                    break;
            }
        }

        private static bool ValidSource(string from) =>
            from.Equals("SERVER", StringComparison.OrdinalIgnoreCase) || ValidCallsign(from);

        // 主动上报和回答查询不能交错，否则服务器会把两次的行拼在一起。
        private readonly SemaphoreSlim infoGate = new(1);

        private async Task SendInfoAsync(string to, CancellationToken token)
        {
            await infoGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var p = Login;
                string prefix = $"$CR{p.Callsign}:{to}:ATIS:";
                var lines = InfoLines(p.ControllerInfo);
                foreach (var line in lines)
                    await SendAsync(prefix + "T:" + line, token).ConfigureAwait(false);
                await SendAsync(prefix + "E:" + (lines.Length + 1), token).ConfigureAwait(false);
            }
            finally { infoGate.Release(); }
        }

        /// <summary>1 秒内又改过就由后一次发送；can-fsd 接受未经查询的 ATIS 回答，收到 E 后整体替换。</summary>
        public async Task PublishInfoAsync(CanFsdLogin edited)
        {
            try
            {
                await Task.Delay(1000, End.Token).ConfigureAwait(false);
                if (Login.ControllerInfo == edited.ControllerInfo) await SendInfoAsync("SERVER", End.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsTransportError(ex)) { }
        }

        private async Task AnswerQueryAsync(string from, string query, CancellationToken token)
        {
            var p = Login;
            string prefix = $"$CR{p.Callsign}:{from}:";
            switch (query)
            {
                case "ATIS":
                    await SendInfoAsync(from, token).ConfigureAwait(false);
                    break;
                case "RN":
                    await SendAsync(prefix + $"RN:{p.RealName}::{p.Rating}", token).ConfigureAwait(false);
                    break;
                case "CAPS":
                    await SendAsync(prefix + "CAPS:ATCINFO=1", token).ConfigureAwait(false);
                    break;
            }
        }

        /// <summary>最近一次的计划（修改被确认后转给本机其他进程）。</summary>
        public CanFsdPlan PlanOf(string callsign) => PlanBodies.TryGetValue(callsign, out var body)
            ? ParsePlan($"$FP{callsign}:*A:{string.Join(":", body)}", false) : null;

        private static CanFsdPlan ParsePlan(string line, bool amended)
        {
            // $AM 在计划正文前多一个航班呼号；最后一个字段（航路）允许含冒号。
            int n = amended ? 1 : 0;
            var f = line[3..].Split(':', 17 + n);
            if (f.Length < 17 + n) return null;
            string callsign = amended ? f[2] : f[0];
            if (!ValidCallsign(callsign)) return null;
            int.TryParse(f[4+n], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tas);
            return new(callsign, f[3+n], f[5+n], f[9+n], f[16+n], f[8+n], f[2+n], tas, f[15+n], f[14+n])
            {
                DepartureTime = f[6+n], ActualDepartureTime = f[7+n], EnrouteHours = f[10+n], EnrouteMinutes = f[11+n]
            };
        }

        private static CanFsdPilot ParsePilot(string line)
        {
            var f = line.Split(':');
            if (f.Length < 9 || f[0] is not ("@N" or "@Y" or "@S") || !ValidCallsign(f[1]) || !TryCoordinate(f[4], f[5], out var lat, out var lon) ||
                !TryDecimal(f[6], out var altitude) || altitude is < -10000 or > 200000 ||
                !TryDecimal(f[7], out var speed) || speed is < 0 or > 10000 ||
                !uint.TryParse(f[8], NumberStyles.None, CultureInfo.InvariantCulture, out uint pbh)) return null;
            if (f.Length >= 10 && TryDecimal(f[9], out var correction) && Math.Abs(correction) <= 5000)
                altitude += correction;
            double heading = ((pbh >> 2) & 1023) * 360.0 / 1024;
            return new(f[1], lat, lon, (int)Math.Round(altitude), (int)Math.Round(speed), heading,
                f[2].PadLeft(4, '0'), (pbh & 2) != 0, f[0] != "@S", f[0] == "@Y");
        }

        private static CanFsdController ParseController(string line)
        {
            var f = line[1..].Split(':');
            if (f.Length < 7 || !ValidCallsign(f[0]) ||
                !int.TryParse(f[2], out int facility) || !int.TryParse(f[3], out int range) || !int.TryParse(f[4], out int rating) ||
                !TryCoordinate(f[5], f[6], out var lat, out var lon)) return null;
            var wire = f[1].Split('&');
            var frequencies = new decimal[wire.Length];
            for (int i = 0; i < wire.Length; i++)
            {
                if (!int.TryParse(wire[i], NumberStyles.None, CultureInfo.InvariantCulture, out int khz) || khz > 99999) return null;
                frequencies[i] = 100m + khz / 1000m;
            }
            return new CanFsdController(f[0], facility, range, rating, lat, lon, frequencies[0]) { Frequencies = frequencies };
        }

        private static bool TryDecimal(string s, out double n) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out n) && double.IsFinite(n);

        private static bool TryCoordinate(string a, string b, out double lat, out double lon)
        {
            lon = 0;
            return TryDecimal(a, out lat) && TryDecimal(b, out lon) && ValidCoordinate(lat, lon);
        }
    }
}
