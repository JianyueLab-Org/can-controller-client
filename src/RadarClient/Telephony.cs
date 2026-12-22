using System.Text;
using System.Text.RegularExpressions;
using vatsys;

namespace RadarClient;

/// <summary>
/// 航空公司无线电呼号（进程单项 STRIPCALLSIGN_TELEPHONY，用户要求，做法同用户自己的 vatSys 插件 StripCallsign）：
/// 有中文的写成 “AIR CHINA/国航”，只有英文的写英文（“LUFTHANSA”），查不到的留空。按呼号前三个字母（后接数字）查。
/// 数据在程序目录 Callsigns\：ICAO_Airlines.txt 随程序发布（制表符分隔：代码、名称、呼号、国家）；
/// Custom.txt 是用户自己的，优先，更新程序不会覆盖。UTF-8 或 GBK 都可以，改完存盘自动生效。
/// </summary>
public static partial class Telephony
{
    public static string Folder => Path.Combine(Helpers.GetProgramFolder(), "Callsigns");
    public static string TablePath => Path.Combine(Folder, "ICAO_Airlines.txt");
    public static string CustomPath => Path.Combine(Folder, "Custom.txt");

    private const string CustomTemplate = """
        ; 自定义无线电呼号：每行 代码=英文/中文，优先于 ICAO_Airlines.txt，存盘后几秒内生效。
        ; 只写英文或只写中文也可以；等号后面留空则不显示。分号开头的行是说明，不起作用。
        ; 例：
        ;CCA=AIR CHINA/国航
        ;ABC=MY AIRLINE/我的航空

        """;

    private static Dictionary<string, string> _table = new();
    private static (DateTime, DateTime)? _stamp;

    public static int Count => _table.Count;

    /// <summary>该航班的无线电呼号，没有时为空。</summary>
    public static string For(string? callsign)
    {
        if (_stamp == null) Refresh();
        var m = AirlineCallsign().Match(callsign ?? "");
        return m.Success && _table.TryGetValue(m.Groups[1].Value, out var text) ? text : "";
    }

    /// <summary>文件有改动时重读，返回是否重读了（主窗口每秒调用）。</summary>
    public static bool Refresh()
    {
        try
        {
            var stamp = (File.GetLastWriteTimeUtc(TablePath), File.GetLastWriteTimeUtc(CustomPath)); // 文件不存在时返回固定值，不抛异常
            if (_stamp == stamp) return false;
            var table = new Dictionary<string, string>();
            foreach (var path in new[] { TablePath, CustomPath })
                if (File.Exists(path)) Parse(Decode(File.ReadAllBytes(path)), table);
            _table = table;
            _stamp = stamp;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; } // 编辑器正在写，下一秒再读
    }

    /// <summary>自定义文件的路径；还没有时先建一个带说明的。</summary>
    public static string EnsureCustomFile()
    {
        if (!File.Exists(CustomPath))
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(CustomPath, CustomTemplate, new UTF8Encoding(true));
        }
        return CustomPath;
    }

    internal static string Decode(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF'); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936).GetString(bytes);
        }
    }

    /// <summary>两种写法：“代码⇥名称⇥呼号⇥国家”，或“代码=呼号”。后读的覆盖先读的。</summary>
    internal static void Parse(string text, Dictionary<string, string> table)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim('\r', ' ');
            if (line.StartsWith(';')) continue;
            string code, value;
            if (line.Split('\t') is { Length: >= 3 } f)
            {
                (code, value) = (f[0], f[2]);
                if (string.IsNullOrWhiteSpace(value)) continue;
            }
            else if (line.Split('=', 2) is { Length: 2 } kv) (code, value) = (kv[0], kv[1]);
            else continue;
            code = code.Trim().ToUpperInvariant();
            if (code.Length != 3 || !code.All(char.IsAsciiLetterUpper)) continue;
            var parts = value.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var shown = new[] { parts.FirstOrDefault(p => !p.Any(IsCjk))?.ToUpperInvariant(), parts.FirstOrDefault(p => p.Any(IsCjk)) };
            table[code] = string.Join("/", shown.Where(p => p != null));
        }
    }

    private static bool IsCjk(char c) => c is >= '\u2E80' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF';

    [GeneratedRegex(@"^([A-Z]{3})\d")] private static partial Regex AirlineCallsign();
}
