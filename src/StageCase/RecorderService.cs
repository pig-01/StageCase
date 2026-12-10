using System.ComponentModel;
using System.Diagnostics;

namespace StageCase;

/// <summary>
/// 透過外部 playwright-cli 程序錄製使用者操作。
/// 使用專屬 session（-s=stagecase-record），避免干擾使用者其他 session。
/// </summary>
public sealed class RecorderService
{
    public const string SessionName = "stagecase-record";
    public const string InstallHint = "找不到或無法執行 playwright-cli。請先安裝：npm install -g @playwright/cli@latest（需 Node.js 20+），或在上方填入 playwright-cli 的完整路徑。";

    public string CliPath { get; set; } = "playwright-cli";
    public string WorkingDirectory { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 120;
    public bool IsRecording { get; private set; }

    public sealed record CommandResult(int ExitCode, string Stdout, string Stderr, string? Error)
    {
        public bool Success => Error is null && ExitCode == 0;
        public string Describe(string step) =>
            Error is not null
                ? $"{step}失敗：{Error}\n{InstallHint}"
                : $"{step}失敗（exit code {ExitCode}）\n{Stderr.Trim()}\n{Stdout.Trim()}".Trim();
    }

    public async Task<CommandResult> StartAsync(string url)
    {
        var open = await RunAsync("open", url, "--headed");
        if (!open.Success) return open;

        var start = await RunAsync("recording-start");
        if (!start.Success)
        {
            await RunAsync("close"); // 清理已開啟的瀏覽器
            return start;
        }

        IsRecording = true;
        return start;
    }

    public async Task<CommandResult> StopAsync()
    {
        try
        {
            return await RunAsync("recording-stop");
        }
        finally
        {
            IsRecording = false;
            await RunAsync("close"); // 不論成功失敗都嘗試清理
        }
    }

    public async Task<CommandResult> RunAsync(params string[] args)
    {
        var resolved = CliResolver.Resolve(CliPath);
        if (!resolved.Found)
            return new CommandResult(-1, "", "", $"找不到 playwright-cli 執行檔「{CliPath}」");
        var workDir = string.IsNullOrWhiteSpace(WorkingDirectory) ? Directory.GetCurrentDirectory() : WorkingDirectory;
        if (!Directory.Exists(workDir))
            return new CommandResult(-1, "", "", $"工作目錄不存在：{workDir}（請到設定修正）");
        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDir,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        var exe = resolved.Exe;
        // Windows 的 npm shim 是 .cmd/.bat，需經 cmd.exe 啟動
        if (OperatingSystem.IsWindows() &&
            (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) ||
             exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add(exe);
        }
        else
        {
            psi.FileName = exe;
        }
        foreach (var a in resolved.PrefixArgs) psi.ArgumentList.Add(a);
        psi.ArgumentList.Add($"-s={SessionName}");
        foreach (var arg in args) psi.ArgumentList.Add(arg);

        try
        {
            using var process = Process.Start(psi);
            if (process is null)
                return new CommandResult(-1, "", "", "無法啟動程序");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 5, 3600)));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* 已結束 */ }
                return new CommandResult(-1, await Safe(stdoutTask), await Safe(stderrTask), $"指令逾時（{TimeoutSeconds} 秒）");
            }
            return new CommandResult(process.ExitCode, await stdoutTask, await stderrTask, null);
        }
        catch (Exception ex)
        {
            return new CommandResult(-1, "", "", ex.Message);
        }
    }

    private static async Task<string> Safe(Task<string> t)
    {
        try { return await t.WaitAsync(TimeSpan.FromSeconds(2)); } catch { return ""; }
    }
}
