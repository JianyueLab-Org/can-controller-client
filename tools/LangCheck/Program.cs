// 检查界面文字的英文是否齐全：从源码里找出全部中文文字（XAML 属性和文本、C# 字符串），与 src/RadarClient/Lang/en.txt 对照。
// 拼接和插值的文字写成模板，变化的部分依次为 {0}、{1}…。
// 用法：dotnet run --project tools/LangCheck            列出缺少的（有缺少时退出码为 1）和多余的
//       dotnet run --project tools/LangCheck -- --all   按文件列出全部文字
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

Console.OutputEncoding = Encoding.UTF8;
var root = AppContext.BaseDirectory;
while (!File.Exists(Path.Combine(root, "CanRadar.slnx"))) root = Path.GetDirectoryName(root) ?? throw new Exception("找不到仓库根目录");
bool all = args.Contains("--all");
var found = new Dictionary<string, string>();

foreach (var dir in new[] { "src/RadarClient", "src/RadarCore", "plugins" })
    foreach (var file in Directory.EnumerateFiles(Path.Combine(root, dir), "*.*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
    {
        var name = Path.GetRelativePath(root, file).Replace('\\', '/');
        if (name.Contains("/obj/") || name.Contains("/bin/")) continue;
        if (name.EndsWith(".axaml"))
        {
            foreach (var e in XDocument.Load(file).Descendants())
            {
                foreach (var a in e.Attributes()) Add(name, a.Value);
                foreach (var t in e.Nodes().OfType<XText>()) Add(name, t.Value.Trim());
            }
        }
        else if (name.EndsWith(".cs"))
            foreach (var node in CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
                if (IsText(node) && !(node.Parent is ExpressionSyntax p && (IsText(p) || p is ParenthesizedExpressionSyntax && p.Parent is ExpressionSyntax q && IsText(q))))
                {
                    int holes = 0;
                    Add(name, Template(node, ref holes));
                }
    }

if (all)
{
    foreach (var g in found.GroupBy(f => f.Value))
    {
        Console.WriteLine("# " + g.Key);
        foreach (var (text, _) in g) Console.WriteLine(text.Replace("\n", "\\n"));
    }
    return 0;
}
var known = File.ReadLines(Path.Combine(root, "src/RadarClient/Lang/en.txt")).Where(l => l.Length > 0 && l[0] != '#' && l.Contains('\t'))
    .Select(l => l[..l.IndexOf('\t')].Replace("\\n", "\n")).ToHashSet();
var missing = found.Where(f => !known.Contains(f.Key)).ToList();
foreach (var (text, file) in missing) Console.WriteLine($"缺少 {file}：{text.Replace("\n", "\\n")}");
foreach (var text in known.Where(k => !found.ContainsKey(k))) Console.WriteLine("多余：" + text.Replace("\n", "\\n"));
Console.WriteLine($"界面文字 {found.Count} 条，缺少英文 {missing.Count} 条。");
return missing.Count == 0 ? 0 : 1;

void Add(string file, string text)
{
    if (Regex.IsMatch(text, "[\u4e00-\u9fff]")) found.TryAdd(text, file);
}

static bool IsText(SyntaxNode n) => n is InterpolatedStringExpressionSyntax || n.IsKind(SyntaxKind.StringLiteralExpression)
    || n is BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AddExpression } b && (IsText(b.Left) || IsText(b.Right));

static string Template(ExpressionSyntax node, ref int holes)
{
    switch (node)
    {
        case LiteralExpressionSyntax l when l.IsKind(SyntaxKind.StringLiteralExpression): return l.Token.ValueText.Replace("\r\n", "\n");
        case BinaryExpressionSyntax b when IsText(b): return Template(b.Left, ref holes) + Template(b.Right, ref holes);
        case InterpolatedStringExpressionSyntax s:
            var text = new StringBuilder();
            foreach (var part in s.Contents)
                text.Append(part is InterpolatedStringTextSyntax t ? t.TextToken.ValueText : "{" + holes++ + "}");
            return text.ToString();
        default: return "{" + holes++ + "}";
    }
}
