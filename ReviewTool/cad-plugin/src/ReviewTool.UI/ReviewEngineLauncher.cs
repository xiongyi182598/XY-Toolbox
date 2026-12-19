using System.Diagnostics;
using System.IO;
using System.Reflection;
using ReviewTool.Core.Client;

namespace ReviewTool.UI;

/// <summary>
/// 审查内核进程管理器：在用户点击审图时自动探活并在后台静默拉起 review-engine。
/// </summary>
public static class ReviewEngineLauncher
{
    private static readonly object SyncLock = new();
    private static Process? _managedProcess;

    public static async Task<(bool Ready, string Message)> EnsureRunningAsync(
        ReviewEngineClient client,
        CancellationToken ct = default)
    {
        if (await client.CheckHealthAsync(ct).ConfigureAwait(false))
            return (true, "审查内核已就绪");

        var engineDir = ResolveEngineDirectory();
        if (engineDir is null)
            return (false, "未找到 review-engine 目录，请设置 REVIEW_ENGINE_DIR 环境变量或手动启动 run_server.py");

        var serverScript = Path.Combine(engineDir, "run_server.py");
        var pythonExe = ResolvePythonExecutable();
        if (pythonExe is null)
            return (false, "未找到 Python 解释器，请手动启动 review-engine/run_server.py");

        lock (SyncLock)
        {
            if (_managedProcess is null || _managedProcess.HasExited)
            {
                var psi = new ProcessStartInfo
                {
                    FileName = pythonExe,
                    Arguments = $"\"{serverScript}\"",
                    WorkingDirectory = engineDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                };
                _managedProcess = Process.Start(psi);
            }
        }

        // 最多等待 30 秒让 FastAPI 与 Shapely 完成首次冷启动，若进程提前退出则立即返回错误
        for (int i = 0; i < 60; i++)
        {
            await Task.Delay(500, ct).ConfigureAwait(false);
            if (await client.CheckHealthAsync(ct).ConfigureAwait(false))
                return (true, "已自动拉起本地审查内核");

            lock (SyncLock)
            {
                if (_managedProcess is not null && _managedProcess.HasExited)
                    return (false, $"本地审查内核启动后异常退出（退出码 {_managedProcess.ExitCode}），请检查 Python 依赖");
            }
        }

        return (false, "本地审查内核启动超时（>30秒），请检查 Python 依赖环境");
    }

    public static void StopIfManaged()
    {
        lock (SyncLock)
        {
            try
            {
                if (_managedProcess is not null && !_managedProcess.HasExited)
                    _managedProcess.Kill();
            }
            catch
            {
                // 忽略退出阶段进程清理异常
            }
            finally
            {
                _managedProcess?.Dispose();
                _managedProcess = null;
            }
        }
    }

    private static string? ResolveEngineDirectory()
    {
        var envDir = Environment.GetEnvironmentVariable("REVIEW_ENGINE_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && File.Exists(Path.Combine(envDir, "run_server.py")))
            return envDir;

        var asmDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? string.Empty;
        var candidates = new[]
        {
            Path.Combine(asmDir, "review-engine"),
            Path.GetFullPath(Path.Combine(asmDir, "..", "review-engine")),
            @"D:\RuanJian\XY-Toolbox\ReviewTool\review-engine",
        };

        return candidates.FirstOrDefault(dir => File.Exists(Path.Combine(dir, "run_server.py")));
    }

    private static string? ResolvePythonExecutable()
    {
        var candidates = new[]
        {
            @"F:\自制软件\GPT6建模\jzxz\Settings\IsolatedPython\python.exe",
            @"F:\自制软件\GPT6建模\jzxz\Settings\IsolatedPython\pythonw.exe",
        };

        foreach (var c in candidates)
        {
            if (File.Exists(c))
                return c;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(';'))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var pw = Path.Combine(dir.Trim(), "pythonw.exe");
            if (File.Exists(pw)) return pw;
            var p = Path.Combine(dir.Trim(), "python.exe");
            if (File.Exists(p)) return p;
        }

        return null;
    }
}
