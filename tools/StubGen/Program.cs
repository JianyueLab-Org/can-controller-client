// StubGen：为 vatSys 兼容层生成缺失成员的空实现，也用来检查插件引用是否都能解析。
//
// 用法：StubGen <vatSys.dll> <输出 Generated.cs 或 "-"(只检查)> <vatSys 反编译源码目录> <插件目录>...
//
// 做法：读取每个插件 DLL 的元数据，收集它引用的 vatSys 程序集里的类型与成员（含精确签名），
// 用反射对照已编译的 vatSys.dll（含继承成员），缺什么就生成什么：
//   方法 → 返回默认值；属性 → 自动属性；事件 → 空事件；字段 → 字段；构造函数 → 空构造函数；
//   新的值类型 → 从 vatSys 源码复制同名枚举（找不到则为空枚举）。
// 签名里引用了 System.* / vatsys.* 以外程序集（SharpDX、Harmony 等）的成员跳过并列出。
// 重新生成前先删掉 Generated.cs 再编译 vatSys，否则旧的生成成员会被当成已存在。

using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;

if (args.Length < 4)
{
    Console.Error.WriteLine("用法：StubGen <vatSys.dll> <输出.cs|-> <vatSys源码目录> <插件目录>...");
    return 2;
}

var facade = Assembly.LoadFrom(Path.GetFullPath(args[0]));
var outFile = args[1];
var sourceDir = args[2];
var pluginDirs = args.Skip(3).ToArray();

var types = new SortedDictionary<string, TypeInfo2>(StringComparer.Ordinal); // key: "vatsys.FDP2+FDR"
var unsupported = new SortedSet<string>();
var pluginCount = 0;

foreach (var dir in pluginDirs)
foreach (var file in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
{
    using var fs = File.OpenRead(file);
    using var pe = new PEReader(fs);
    if (!pe.HasMetadata) continue;
    var md = pe.GetMetadataReader();
    if (!md.AssemblyReferences.Any(h => md.GetString(md.GetAssemblyReference(h).Name) == "vatSys")) continue;
    pluginCount++;
    var provider = new Provider(md, types);

    // 继承自 vatSys 类型的插件类
    foreach (var th in md.TypeDefinitions)
    {
        var td = md.GetTypeDefinition(th);
        if (!td.BaseType.IsNil && td.BaseType.Kind == HandleKind.TypeReference
            && provider.FromRef((TypeReferenceHandle)td.BaseType, false) is { IsVatsys: true } bt)
            types[bt.Key].IsBase = true;
    }

    // 只作为类型出现（局部变量、typeof、泛型参数等）而没有成员引用的 vatSys 类型
    foreach (var trh in md.TypeReferences)
        provider.FromRef(trh, false);

    foreach (var mh in md.MemberReferences)
    {
        var mr = md.GetMemberReference(mh);
        if (mr.Parent.Kind != HandleKind.TypeReference) continue;
        var parent = provider.FromRef((TypeReferenceHandle)mr.Parent, false);
        if (!parent.IsVatsys) continue;
        var t = types[parent.Key];
        var name = md.GetString(mr.Name);
        var blob = md.GetBlobReader(mr.Signature);
        var header = blob.ReadSignatureHeader();
        blob.Reset();
        var decoder = new SignatureDecoder<TRef, object>(provider, md, null);
        if (header.Kind == SignatureKind.Field)
        {
            var ft = decoder.DecodeFieldSignature(ref blob);
            var m = new Member { Kind = "field", Name = name, Type = ft, Ps = ImmutableArray<TRef>.Empty };
            if (!m.Supported) { unsupported.Add($"{parent.Key}.{name}"); continue; }
            t.Members.TryAdd(m.Sig, m);
        }
        else
        {
            var sig = decoder.DecodeMethodSignature(ref blob);
            var m = new Member { Kind = name == ".ctor" ? "ctor" : "method", Name = name, Type = sig.ReturnType, Ps = sig.ParameterTypes, Static = !sig.Header.IsInstance };
            if (!m.Supported) { unsupported.Add($"{parent.Key}.{name}"); continue; }
            t.Members.TryAdd(m.Sig, m);
        }
    }
}

// ---------- 对照 vatSys.dll，找出缺失 ----------
const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
var missing = new List<string>();
var conflicts = new List<string>();
foreach (var t in types.Values)
{
    t.Existing = facade.GetType(t.Key);
    foreach (var m in t.Members.Values)
    {
        m.Missing = t.Existing == null || !Exists(t.Existing, m);
        if (m.Missing) missing.Add($"{t.Key}.{m.Name}");
    }
}

static bool Exists(Type type, Member m)
{
    static string Simple(Type p)
    {
        var n = (p.IsByRef ? p.GetElementType() : p).Name;
        var i = n.IndexOf('`');
        return i >= 0 ? n[..i] : n;
    }
    bool ParamsMatch(ParameterInfo[] ps) =>
        ps.Length == m.Ps.Length && ps.Select(p => Simple(p.ParameterType)).SequenceEqual(m.Ps.Select(p => p.Simple));

    switch (m.Kind)
    {
        case "field":
            for (var t = type; t != null; t = t.BaseType)
                if (t.GetField(m.Name, All) != null) return true;
            return false;
        case "ctor":
            return type.GetConstructors(All).Any(c => ParamsMatch(c.GetParameters()));
        default:
            for (var t = type; t != null; t = t.BaseType)
                if (t.GetMethods(All).Any(x => x.Name == m.Name && ParamsMatch(x.GetParameters()))) return true;
            return false;
    }
}

Console.WriteLine($"插件 {pluginCount} 个，引用 vatSys 类型 {types.Count} 个、成员 {types.Values.Sum(t => t.Members.Count)} 个。");
Console.WriteLine($"缺失：类型 {types.Values.Count(t => t.Existing == null)} 个，成员 {missing.Count} 个。");
if (unsupported.Count > 0)
    Console.WriteLine($"签名依赖 SharpDX / Harmony 等外部程序集、不生成的成员 {unsupported.Count} 个：\n  " + string.Join("\n  ", unsupported));

if (outFile == "-")
{
    foreach (var m in missing) Console.WriteLine("  缺 " + m);
    return missing.Count == 0 ? 0 : 1;
}

// ---------- 生成 ----------
var enumSources = Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories)
    .Select(f => (File: f, Text: File.ReadAllText(f))).ToList();

string EnumBody(string key)
{
    var parts = key[(key.LastIndexOf('.') + 1)..].Split('+');
    var name = parts[^1];
    var parent = parts.Length > 1 ? parts[^2] : null;
    var rx = new Regex(@"enum\s+" + Regex.Escape(name) + @"\b\s*(?::\s*\w+\s*)?\{(?<b>[^}]*)\}", RegexOptions.Singleline);
    foreach (var (f, text) in enumSources.OrderByDescending(s => parent != null && Regex.IsMatch(s.Text, @"class\s+" + Regex.Escape(parent) + @"\b")))
    {
        var mm = rx.Match(text);
        if (mm.Success) return Regex.Replace(mm.Groups["b"].Value, @"\s+", " ").Trim();
    }
    return "";
}

// 静态成员的字段在元数据里看不出 static，按 vatSys 源码判断
bool FieldIsStatic(string typeKey, string field)
{
    var name = typeKey[(typeKey.LastIndexOf('+') + 1)..].Split('.')[^1];
    var rx = new Regex(@"public\s+((?:static|const|readonly)\s+)+[\w<>\[\],.? ]+\s+" + Regex.Escape(field) + @"\s*[;=]");
    foreach (var (_, text) in enumSources.Where(s => Regex.IsMatch(s.Text, @"(class|struct)\s+" + Regex.Escape(name) + @"\b")))
    {
        var mm = rx.Match(text);
        if (mm.Success) return mm.Value.Contains("static") || mm.Value.Contains("const");
    }
    return false;
}

static string Init(string cs)
{
    if (cs == "string") return " = \"\";";
    if (cs.EndsWith("[]")) return $" = global::System.Array.Empty<{cs[..^2]}>();";
    var m = Regex.Match(cs, @"^global::System\.Collections\.Generic\.(List|Dictionary|HashSet|SortedList|SortedDictionary|Queue|Stack)<");
    if (m.Success) return " = new();";
    m = Regex.Match(cs, @"^global::System\.Collections\.Generic\.(IList|IEnumerable|ICollection|IReadOnlyList|IReadOnlyCollection)<(?<t>.*)>$");
    if (m.Success) return $" = new global::System.Collections.Generic.List<{m.Groups["t"].Value}>();";
    m = Regex.Match(cs, @"^global::System\.Collections\.Generic\.(IDictionary|IReadOnlyDictionary)<(?<t>.*)>$");
    if (m.Success) return $" = new global::System.Collections.Generic.Dictionary<{m.Groups["t"].Value}>();";
    return ";";
}

// 组织成命名空间 → 顶层类型 → 嵌套类型的树
var roots = new SortedDictionary<string, Node>(StringComparer.Ordinal);
foreach (var t in types.Values)
{
    var ns = t.Key[..t.Key.LastIndexOf('.')];
    var path = t.Key[(ns.Length + 1)..].Split('+');
    var key = ns + "." + path[0];
    if (!roots.TryGetValue(key, out var node)) roots[key] = node = new Node { Ns = ns, Name = path[0], Key = key };
    for (var i = 1; i < path.Length; i++)
    {
        var childKey = node.Key + "+" + path[i];
        if (!node.Children.TryGetValue(path[i], out var child)) node.Children[path[i]] = child = new Node { Ns = ns, Name = path[i], Key = childKey };
        node = child;
    }
    node.Info = t;
}

foreach (var n in roots.Values) Fill(n);
void Fill(Node n)
{
    n.Info ??= types.TryGetValue(n.Key, out var ti) ? ti : new TypeInfo2 { Key = n.Key };
    n.Info.Existing ??= facade.GetType(n.Key);
    foreach (var c in n.Children.Values) Fill(c);
}

bool NeedsEmit(Node n) => (n.Info.Existing == null) || n.Info.Members.Values.Any(m => m.Missing) || n.Children.Values.Any(NeedsEmit);

var sb = new StringBuilder();
sb.AppendLine("// <auto-generated>");
sb.AppendLine("// 由 tools/StubGen 根据 vatSys 插件引用的成员生成，不要手改；需要实现的成员移到手写文件后重新生成。");
sb.AppendLine("// 这里的成员都是空实现：方法返回默认值，属性 / 字段 / 事件只有存储。");
sb.AppendLine("// </auto-generated>");
sb.AppendLine("// vatSys 插件只在 Windows 版本加载，生成的成员也只在 Windows 目标里编译（签名里有 WinForms 类型）。");
sb.AppendLine("#if WINDOWS");
sb.AppendLine("#pragma warning disable CS0067, CS0108, CS0114, CS0649, CS8618, CS8625, CS0618");
foreach (var group in roots.Values.Where(NeedsEmit).GroupBy(n => n.Ns))
{
    sb.AppendLine();
    sb.AppendLine($"namespace {group.Key}");
    sb.AppendLine("{");
    foreach (var n in group) Emit(n, 1);
    sb.AppendLine("}");
}
sb.AppendLine("#endif");
File.WriteAllText(outFile, sb.ToString());
Console.WriteLine("已生成 " + outFile);
return 0;

void Emit(Node n, int indent)
{
    var sp = new string(' ', indent * 4);
    var t = n.Info;
    var existing = t.Existing;
    if (existing != null && (existing.IsEnum || !existing.IsClass && existing.IsValueType)) return; // 已有的枚举 / 结构不改
    if (existing == null && !t.Members.Values.Any() && !n.Children.Any() && (t.IsValueType || EnumBody(n.Key) is { Length: > 0 }))
    {
        sb.AppendLine($"{sp}public enum {n.Name} {{ {EnumBody(n.Key)} }}");
        return;
    }
    if (existing == null && t.IsValueType)
    {
        sb.AppendLine($"{sp}public partial struct {n.Name}");
    }
    else
    {
        var isStatic = existing != null
            ? existing.IsAbstract && existing.IsSealed
            : !t.UsedAsType && !t.IsBase && t.Members.Values.All(m => m.Kind != "ctor" && (m.Kind == "field" ? FieldIsStatic(n.Key, m.Name) : m.Static));
        var isInterface = existing?.IsInterface == true;
        sb.AppendLine($"{sp}public {(isStatic ? "static " : "")}partial {(isInterface ? "interface" : "class")} {n.Name}");
        t.EmittedStatic = isStatic;
    }
    sb.AppendLine($"{sp}{{");
    var inner = sp + "    ";

    var props = new Dictionary<string, (string Type, bool Static)>();
    var events = new Dictionary<string, (string Type, bool Static)>();
    foreach (var m in t.Members.Values.Where(m => m.Missing).OrderBy(m => m.Name, StringComparer.Ordinal))
    {
        if (m.Kind == "method" && (m.Name.StartsWith("get_") || m.Name.StartsWith("set_")) && !(m.Name == "get_Item" || m.Name == "set_Item"))
        {
            var pn = m.Name[4..];
            var pt = m.Name.StartsWith("get_") ? m.Type.Cs : m.Ps[^1].Cs;
            props.TryAdd(pn, (pt, m.Static));
            continue;
        }
        if (m.Kind == "method" && (m.Name.StartsWith("add_") || m.Name.StartsWith("remove_")))
        {
            var en = m.Name[(m.Name.IndexOf('_') + 1)..];
            events.TryAdd(en, (m.Ps[0].Cs, m.Static));
            continue;
        }
        var st = (m.Kind == "field" ? FieldIsStatic(n.Key, m.Name) : m.Static) ? "static " : "";
        var ps = string.Join(", ", m.Ps.Select((p, i) => $"{(p.ByRef ? "ref " : "")}{p.Cs} p{i}"));
        switch (m.Kind)
        {
            case "field":
                sb.AppendLine($"{inner}public {st}{m.Type.Cs} {m.Name}{Init(m.Type.Cs)}");
                break;
            case "ctor":
                sb.AppendLine($"{inner}public {n.Name}({ps}) {{ }}");
                break;
            default:
                var body = m.Type.Cs == "void" ? "{ }" : "=> default;";
                sb.AppendLine($"{inner}public {st}{m.Type.Cs} {m.Name}({ps}) {body}");
                break;
        }
    }
    foreach (var (name, (type, isStatic)) in props.OrderBy(p => p.Key, StringComparer.Ordinal))
    {
        var init = Init(type);
        sb.AppendLine($"{inner}public {(isStatic ? "static " : "")}{type} {name} {{ get; set; }}{(init == ";" ? "" : init)}");
    }
    foreach (var (name, (type, isStatic)) in events.OrderBy(p => p.Key, StringComparer.Ordinal))
        sb.AppendLine($"{inner}public {(isStatic ? "static " : "")}event {type} {name};");
    foreach (var c in n.Children.Values.Where(NeedsEmit)) Emit(c, indent + 1);
    sb.AppendLine($"{sp}}}");
}

// ======================================================================

class TypeInfo2
{
    public string Key;
    public bool IsValueType;
    public bool UsedAsType;
    public bool IsBase;
    public bool EmittedStatic;
    public Type Existing;
    public Dictionary<string, Member> Members = new();
}

class Node
{
    public string Ns, Name, Key;
    public TypeInfo2 Info;
    public SortedDictionary<string, Node> Children = new(StringComparer.Ordinal);
}

class Member
{
    public string Kind, Name;
    public TRef Type;
    public ImmutableArray<TRef> Ps;
    public bool Static;
    public bool Missing;
    public bool Supported => (Type == null || Type.Supported) && Ps.All(p => p.Supported);
    public string Sig => $"{Kind} {Name}({string.Join(",", Ps.Select(p => p.Cs))})";
}

class TRef
{
    public string Cs = "object";
    public string Simple = "Object";
    public bool Supported = true;
    public bool ByRef;
    public bool IsVatsys;
    public string Key;
}

class Provider(MetadataReader md, SortedDictionary<string, TypeInfo2> types) : ISignatureTypeProvider<TRef, object>
{
    private static readonly HashSet<string> SystemAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "mscorlib", "netstandard", "System", "System.Core", "System.Drawing", "System.Windows.Forms", "System.Xml",
        "System.Xml.Linq", "System.Runtime", "System.Collections", "System.Net.Http", "System.ComponentModel.Composition",
    };

    public TRef FromRef(TypeReferenceHandle h, bool valueType)
    {
        var tr = md.GetTypeReference(h);
        var names = new List<string> { md.GetString(tr.Name) };
        var scope = tr.ResolutionScope;
        var ns = md.GetString(tr.Namespace);
        while (scope.Kind == HandleKind.TypeReference)
        {
            var outer = md.GetTypeReference((TypeReferenceHandle)scope);
            names.Insert(0, md.GetString(outer.Name));
            ns = md.GetString(outer.Namespace);
            scope = outer.ResolutionScope;
        }
        var asm = scope.Kind == HandleKind.AssemblyReference ? md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name) : "";
        string Strip(string s) => s.Contains('`') ? s[..s.IndexOf('`')] : s;
        var r = new TRef { Simple = Strip(names[^1]) };
        if (asm == "vatSys")
        {
            r.IsVatsys = true;
            r.Key = ns + "." + string.Join("+", names);
            r.Cs = "global::" + ns + "." + string.Join(".", names.Select(Strip));
            if (!types.TryGetValue(r.Key, out var ti)) types[r.Key] = ti = new TypeInfo2 { Key = r.Key };
            if (valueType) ti.IsValueType = true;
            return r;
        }
        if (SystemAssemblies.Contains(asm) || asm.StartsWith("System.") || asm.StartsWith("Microsoft.Win32") || asm == "SharpDX" || asm == "SharpDX.Mathematics" || asm == "RossCarlson.Vatsim.Network")
        {
            r.Cs = "global::" + ns + "." + string.Join(".", names.Select(Strip));
            return r;
        }
        r.Supported = false;
        r.Cs = $"/*{asm}*/{ns}.{string.Join(".", names)}";
        return r;
    }

    private TRef Use(TRef r)
    {
        if (r.IsVatsys) types[r.Key].UsedAsType = true;
        return r;
    }

    public TRef GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) =>
        Use(FromRef(handle, rawTypeKind == (byte)SignatureTypeKind.ValueType));

    public TRef GetPrimitiveType(PrimitiveTypeCode t) => t switch
    {
        PrimitiveTypeCode.Void => new TRef { Cs = "void", Simple = "Void" },
        PrimitiveTypeCode.Boolean => new TRef { Cs = "bool", Simple = "Boolean" },
        PrimitiveTypeCode.Char => new TRef { Cs = "char", Simple = "Char" },
        PrimitiveTypeCode.SByte => new TRef { Cs = "sbyte", Simple = "SByte" },
        PrimitiveTypeCode.Byte => new TRef { Cs = "byte", Simple = "Byte" },
        PrimitiveTypeCode.Int16 => new TRef { Cs = "short", Simple = "Int16" },
        PrimitiveTypeCode.UInt16 => new TRef { Cs = "ushort", Simple = "UInt16" },
        PrimitiveTypeCode.Int32 => new TRef { Cs = "int", Simple = "Int32" },
        PrimitiveTypeCode.UInt32 => new TRef { Cs = "uint", Simple = "UInt32" },
        PrimitiveTypeCode.Int64 => new TRef { Cs = "long", Simple = "Int64" },
        PrimitiveTypeCode.UInt64 => new TRef { Cs = "ulong", Simple = "UInt64" },
        PrimitiveTypeCode.Single => new TRef { Cs = "float", Simple = "Single" },
        PrimitiveTypeCode.Double => new TRef { Cs = "double", Simple = "Double" },
        PrimitiveTypeCode.String => new TRef { Cs = "string", Simple = "String" },
        PrimitiveTypeCode.Object => new TRef { Cs = "object", Simple = "Object" },
        PrimitiveTypeCode.IntPtr => new TRef { Cs = "nint", Simple = "IntPtr" },
        PrimitiveTypeCode.UIntPtr => new TRef { Cs = "nuint", Simple = "UIntPtr" },
        _ => new TRef { Supported = false },
    };

    public TRef GetGenericInstantiation(TRef g, ImmutableArray<TRef> args) => new()
    {
        Cs = $"{g.Cs}<{string.Join(", ", args.Select(a => a.Cs))}>",
        Simple = g.Simple,
        Supported = g.Supported && args.All(a => a.Supported),
    };

    public TRef GetSZArrayType(TRef e) => new() { Cs = e.Cs + "[]", Simple = e.Simple + "[]", Supported = e.Supported };
    public TRef GetArrayType(TRef e, ArrayShape shape) => new() { Cs = $"{e.Cs}[{new string(',', shape.Rank - 1)}]", Simple = e.Simple + "[]", Supported = e.Supported };
    public TRef GetByReferenceType(TRef e) => new() { Cs = e.Cs, Simple = e.Simple, Supported = e.Supported, ByRef = true };
    public TRef GetPointerType(TRef e) => new() { Supported = false };
    public TRef GetPinnedType(TRef e) => e;
    public TRef GetModifiedType(TRef m, TRef u, bool req) => u;
    public TRef GetFunctionPointerType(MethodSignature<TRef> s) => new() { Supported = false };
    public TRef GetGenericMethodParameter(object c, int i) => new() { Supported = false };
    public TRef GetGenericTypeParameter(object c, int i) => new() { Supported = false };
    public TRef GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => new() { Supported = false };
    public TRef GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) =>
        r.GetTypeSpecification(h).DecodeSignature(this, c);
}
