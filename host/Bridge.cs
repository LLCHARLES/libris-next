using System;
using System.Text.Json;

namespace LibrisNext.Host;

/// <summary>JS↔C# 桥。协议见 docs/bridge-protocol.md。异常回 ok:false 并记日志，不弹崩溃框。</summary>
public sealed class Bridge
{
    private readonly Action<string> _reply;

    public Bridge(Action<string> reply) => _reply = reply;

    public void Handle(string json)
    {
        long id = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            id = root.GetProperty("id").GetInt64();
            var type = root.GetProperty("type").GetString();
            object? result = type switch
            {
                "ping" => "pong v0.2.0-dev",
                // 第 1 期：search / detail 接现有后端接口
                // 第 2 期：place 接 AD 放置与 Rust 转换器
                _ => throw new NotSupportedException($"未实现: {type}"),
            };
            _reply(JsonSerializer.Serialize(new { id, ok = true, result }));
        }
        catch (Exception ex)
        {
            Log.Write(ex);
            _reply(JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }));
        }
    }
}
