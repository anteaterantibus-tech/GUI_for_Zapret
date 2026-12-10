using System.Diagnostics;
using System.Text;

namespace Zapret.App;

/// <summary>
/// Replaces the running single-file exe after the process exits, then starts it again.
/// A tiny cmd script is used because Windows locks the exe while it is running.
/// </summary>
public static class ShellUpdater
{
    public static void Launch(string newExe)
    {
        var current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current) || !File.Exists(current))
            throw new InvalidOperationException("Не удалось определить путь текущего exe.");
        if (!File.Exists(newExe))
            throw new InvalidOperationException("Файл обновления не найден.");

        var dir = Path.Combine(Path.GetTempPath(), "ZapretControl-update");
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "apply-update.cmd");
        var log = Path.Combine(dir, "update.log");

        var text = new StringBuilder();
        text.AppendLine("@echo off");
        text.AppendLine("setlocal");
        text.AppendLine($"echo %DATE% %TIME% start >> \"{log}\"");
        text.AppendLine(":wait");
        text.AppendLine($"tasklist /FI \"PID eq {Environment.ProcessId}\" 2>nul | find \"{Environment.ProcessId}\" >nul");
        text.AppendLine("if not errorlevel 1 (");
        text.AppendLine("  timeout /t 1 /nobreak >nul");
        text.AppendLine("  goto wait");
        text.AppendLine(")");
        text.AppendLine($"copy /Y \"{current}\" \"{current}.bak\" >nul 2>&1");
        text.AppendLine($"copy /Y \"{newExe}\" \"{current}\" >nul 2>&1");
        text.AppendLine("if errorlevel 1 (");
        text.AppendLine($"  echo %DATE% %TIME% copy failed >> \"{log}\"");
        text.AppendLine($"  start \"\" \"{current}\"");
        text.AppendLine("  exit /b 1");
        text.AppendLine(")");
        text.AppendLine($"echo %DATE% %TIME% updated >> \"{log}\"");
        text.AppendLine($"start \"\" \"{current}\"");
        text.AppendLine($"del \"{newExe}\" >nul 2>&1");
        text.AppendLine("del \"%~f0\" >nul 2>&1");

        File.WriteAllText(script, text.ToString(), Encoding.Default);

        Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = "/c \"" + script + "\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = dir
        });
    }
}
