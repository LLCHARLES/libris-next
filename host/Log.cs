using System;
using System.IO;

namespace LibrisNext.Host;

/// <summary>日志进 %LOCALAPPDATA%\Libris，与现版同路径。</summary>
public static class Log
{
    public static void Write(Exception ex)
    {
        try
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Libris");
            Directory.CreateDirectory(dir);
            File.AppendAllText(
                Path.Combine(dir, $"libris-{DateTime.Now:yyyyMMdd}.log"),
                $"{DateTime.Now:O} {ex}\n");
        }
        catch { /* 日志失败不影响面板 */ }
    }
}
