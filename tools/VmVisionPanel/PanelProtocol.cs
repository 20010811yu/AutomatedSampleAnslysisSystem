using System.Collections.Generic;
using System.Text.Json;

namespace VmVisionPanel;

/// <summary>面板与宿主之间的 JSON 行协议（一行一条消息，UTF-8）。</summary>
public static class PanelProtocol
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(object payload) => JsonSerializer.Serialize(payload, Options);

    /// <summary>解析一条命令消息；非对象/无 cmd 字段返回 null。</summary>
    public static PanelCommand? Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("cmd", out var cmdEl))
            {
                return null;
            }

            var cmd = cmdEl.GetString();
            if (string.IsNullOrWhiteSpace(cmd))
            {
                return null;
            }

            return new PanelCommand(cmd!, root.Clone());
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>解析后的命令（保留原始 JSON 体供取参）。</summary>
public sealed class PanelCommand
{
    public string Cmd { get; }

    private readonly JsonElement _body;

    public PanelCommand(string cmd, JsonElement body)
    {
        Cmd = cmd;
        _body = body;
    }

    public string? Str(string name) =>
        _body.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    /// <summary>读取字符串数组参数（如 load 命令的 imageKeys）。</summary>
    public List<string> StrList(string name) => PanelJson.StrListFromElement(_body, name);
}

/// <summary>宿主侧使用的宽松 JSON 读取器（供 VmPanelBridgeService 解析事件行）。</summary>
public static class PanelJson
{
    public static Dictionary<string, JsonElement> Parse(string line)
    {
        var map = new Dictionary<string, JsonElement>();
        try
        {
            using var doc = JsonDocument.Parse(line);
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                map[p.Name] = p.Value.Clone();
            }
        }
        catch (JsonException)
        {
            // 非法行忽略
        }

        return map;
    }

    public static string? Str(Dictionary<string, JsonElement> map, string name) =>
        map.TryGetValue(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    /// <summary>从原始 JsonElement 对象体读取字符串数组（供 PanelCommand 使用）。</summary>
    public static List<string> StrListFromElement(JsonElement body, string name)
    {
        var list = new List<string>();
        if (body.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                {
                    list.Add(s);
                }
            }
        }

        return list;
    }

    public static bool Bool(Dictionary<string, JsonElement> map, string name, bool fallback = false) =>
        map.TryGetValue(name, out var el) && el.ValueKind == JsonValueKind.True ? true
        : map.TryGetValue(name, out el) && el.ValueKind == JsonValueKind.False ? false
        : fallback;

    public static long Long(Dictionary<string, JsonElement> map, string name, long fallback = 0) =>
        map.TryGetValue(name, out var el) && el.TryGetInt64(out var v) ? v : fallback;

    public static List<string> StrList(Dictionary<string, JsonElement> map, string name)
    {
        var list = new List<string>();
        if (map.TryGetValue(name, out var el) && el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
                {
                    list.Add(s);
                }
            }
        }

        return list;
    }
}
