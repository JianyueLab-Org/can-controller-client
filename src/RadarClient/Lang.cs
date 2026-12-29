using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace RadarClient;

/// <summary>
/// 界面语言（中文 / English）。代码和 XAML 里一律写中文，英文放在 Lang/en.txt；显示时才换成英文：
/// 文字最后都落到 TextBlock.Text 或窗口标题上，在那里统一替换，所以菜单 Header、按钮 Content 等属性仍是中文原文，
/// 按这些文字查找控件的插件不受影响，切换语言也不用重启。
/// 自己画的文字（FormattedText、Run）要用 <see cref="T"/>。对照表里没有的文字（配置包里的名称、收到的消息）原样显示。
/// </summary>
public static class Lang
{
    private sealed class Shown { public string Original = "", Current = ""; }

    private static readonly ConditionalWeakTable<AvaloniaObject, Shown> Texts = new();
    private static readonly ConditionalWeakTable<AvaloniaObject, object> Kept = new();
    private static readonly ConcurrentDictionary<string, string> Cache = new();
    private static readonly Lazy<(Dictionary<string, string> Exact, List<(Regex Pattern, string English)> Templates)> Table = new(LoadTable);
    private static readonly Regex Han = new(@"[\u4e00-\u9fff]+", RegexOptions.Compiled);
    private static readonly char[] Separators = ['\n', '；', '：'];
    private static bool _installed, _applying;

    public static bool English { get; private set; }

    /// <summary>换了语言；自己画文字的控件据此重画。</summary>
    public static event Action? Changed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;
        English = ClientSettings.Current.Language == "en";
        TextBlock.TextProperty.Changed.AddClassHandler<TextBlock>((t, e) => OnText(t, TextBlock.TextProperty, e.NewValue as string));
        Window.TitleProperty.Changed.AddClassHandler<Window>((w, e) => OnText(w, Window.TitleProperty, e.NewValue as string));
    }

    /// <summary>切换语言并保存，打开着的窗口立即更新。</summary>
    public static void Set(bool english)
    {
        if (English == english) return;
        English = english;
        ClientSettings.Current.Language = english ? "en" : "zh";
        ClientSettings.Current.Save();
        foreach (var (target, shown) in Texts.ToList())
            Apply(target, target is Window ? Window.TitleProperty : TextBlock.TextProperty, shown);
        Changed?.Invoke();
        vatsys.MMI.RequestRedraw();
    }

    /// <summary>这个控件的文字是内容而不是界面（如中文放行指令），不翻译。</summary>
    public static void Keep(TextBlock text) => Kept.AddOrUpdate(text, text);

    private static void OnText(AvaloniaObject target, StyledProperty<string?> property, string? value)
    {
        if (_applying || Kept.TryGetValue(target, out _)) return;
        if (value == null || !Han.IsMatch(value)) { Texts.Remove(target); return; }
        var shown = Texts.GetValue(target, _ => new Shown());
        shown.Original = shown.Current = value;
        if (English) Apply(target, property, shown);
    }

    private static void Apply(AvaloniaObject target, StyledProperty<string?> property, Shown shown)
    {
        var text = T(shown.Original);
        if (text == shown.Current) return;
        shown.Current = text;
        _applying = true;
        // SetCurrentValue 不会断开绑定，绑定的值变了会再进 OnText
        try { target.SetCurrentValue(property, text); }
        finally { _applying = false; }
    }

    /// <summary>当前语言的文字；中文界面或没有对照时返回原文。</summary>
    public static string T(string text)
    {
        if (!English || string.IsNullOrEmpty(text) || !Han.IsMatch(text)) return text;
        if (Cache.TryGetValue(text, out var known)) return known;
        if (Cache.Count > 5000) Cache.Clear();
        return Cache[text] = Translate(text, 0) ?? text;
    }

    /// <summary>整句 → 模板 → 去掉两端的符号和空白 → 按换行、分号、冒号分段 → 逐个中文词；都没有时为 null。</summary>
    private static string? Translate(string text, int depth)
    {
        if (!Han.IsMatch(text)) return text;
        var (exact, templates) = Table.Value;
        if (exact.TryGetValue(text, out var english)) return english;
        if (depth > 4) return null;
        foreach (var (pattern, template) in templates)
            if (pattern.Match(text) is { Success: true } m)
                return Regex.Replace(template, @"\{(\d+)\}", hole => m.Groups["h" + hole.Groups[1].Value].Value is var value ? Translate(value, depth + 1) ?? value : "");

        // 错误窗口的 “[来源] 内容”
        if (Regex.Match(text, @"^\[([^\]]+)\] (.+)$", RegexOptions.Singleline) is { Success: true } source
            && Translate(source.Groups[2].Value, depth + 1) is { } message)
            return $"[{Translate(source.Groups[1].Value, depth + 1) ?? source.Groups[1].Value}] {message}";

        int start = 0, end = text.Length;
        while (start < end && !char.IsLetterOrDigit(text[start]) && text[start] != '（') start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if ((start > 0 || end < text.Length) && Translate(text[start..end], depth + 1) is { } inner) return text[..start] + inner + text[end..];

        foreach (var separator in Separators)
        {
            if (!text.Contains(separator)) continue;
            var parts = text.Split(separator).Select(p => Translate(p, depth + 1)).ToList();
            if (parts.All(p => p != null)) return string.Join(separator switch { '；' => "; ", '：' => ": ", _ => "\n" }, parts);
        }

        bool complete = true;
        var words = Han.Replace(text, m =>
        {
            if (exact.TryGetValue(m.Value, out var word)) return word;
            complete = false;
            return m.Value;
        });
        return complete ? words.Replace('（', '(').Replace('）', ')') : null;
    }

    private static (Dictionary<string, string>, List<(Regex, string)>) LoadTable()
    {
        var exact = new Dictionary<string, string>();
        var templates = new List<(string Key, string English)>();
        using var reader = new StreamReader(AssetLoader.Open(new Uri("avares://RadarClient/Lang/en.txt")), Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            int tab = line.IndexOf('\t');
            if (tab <= 0 || line[0] == '#') continue;
            string key = line[..tab].Replace("\\n", "\n"), english = line[(tab + 1)..].Replace("\\n", "\n");
            if (english == "=") english = key;
            if (Regex.IsMatch(key, @"\{\d+\}")) templates.Add((key, english));
            else exact[key] = english;
        }
        // 固定文字多的模板先试，“{0} 米”这类最后
        return (exact, templates.OrderByDescending(t => Regex.Replace(t.Key, @"\{\d+\}", "").Length).Select(t =>
            (new Regex("^" + Regex.Replace(Regex.Escape(t.Key), @"\\\{(\d+)}", "(?<h$1>.*?)") + "$", RegexOptions.Singleline | RegexOptions.CultureInvariant), t.English)).ToList());
    }
}
