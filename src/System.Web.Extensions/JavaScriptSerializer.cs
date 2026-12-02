using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace System.Web.Script.Serialization;

/// <summary>
/// 与 .NET Framework JavaScriptSerializer 行为一致的子集：
/// DeserializeObject 把对象转成 Dictionary&lt;string, object&gt;、数组转成 object[]、整数转成 int（超出时 long / decimal）。
/// </summary>
public class JavaScriptSerializer
{
    public int MaxJsonLength { get; set; } = 2097152;
    public int RecursionLimit { get; set; } = 100;

    private static readonly JsonSerializerSettings Settings = new()
    {
        DateParseHandling = DateParseHandling.None,
        MaxDepth = 100,
    };

    public string Serialize(object obj)
    {
        var json = JsonConvert.SerializeObject(obj, Settings);
        if (json.Length > MaxJsonLength) throw new InvalidOperationException("JSON 长度超过 MaxJsonLength。");
        return json;
    }

    public T Deserialize<T>(string input) => input == null ? default : JsonConvert.DeserializeObject<T>(input, Settings);

    public object Deserialize(string input, Type targetType) => input == null ? null : JsonConvert.DeserializeObject(input, targetType, Settings);

    public T ConvertToType<T>(object obj) => obj == null ? default : JToken.FromObject(obj).ToObject<T>();

    public object DeserializeObject(string input)
    {
        if (input == null) throw new ArgumentNullException(nameof(input));
        if (input.Length > MaxJsonLength) throw new ArgumentException("JSON 长度超过 MaxJsonLength。");
        using var reader = new JsonTextReader(new System.IO.StringReader(input)) { DateParseHandling = DateParseHandling.None };
        return Convert(JToken.ReadFrom(reader));
    }

    private static object Convert(JToken token) => token.Type switch
    {
        JTokenType.Object => ((JObject)token).Properties().ToDictionary(p => p.Name, p => Convert(p.Value)),
        JTokenType.Array => ((JArray)token).Select(Convert).ToArray(),
        JTokenType.Integer => token.Value<long>() is var l && l >= int.MinValue && l <= int.MaxValue ? (int)l : (object)l,
        JTokenType.Float => token.Value<decimal>(),
        JTokenType.Boolean => token.Value<bool>(),
        JTokenType.Null or JTokenType.Undefined => null,
        _ => token.Value<string>(),
    };
}
