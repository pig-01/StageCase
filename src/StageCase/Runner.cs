using System.Diagnostics;
using System.Text;

namespace StageCase;

public static class CliResolver
{
    public static (bool Found, string? Resolved, string Exe, List<string> PrefixArgs) Resolve(string configured)
    {
        var tokens = Tokenize(string.IsNullOrWhiteSpace(configured) ? "playwright-cli" : configured.Trim());
        if (tokens.Count == 0) tokens.Add("playwright-cli");
        var exe = tokens[0]; var prefix = tokens.Skip(1).ToList();
        // explicit path
        if (exe.Contains('/') || exe.Contains('\\'))
        {
            if (File.Exists(exe)) return (true, Path.GetFullPath(exe), exe, prefix);
            foreach (var ext in new[] { ".exe", ".cmd", ".bat" })
                if (File.Exists(exe + ext)) return (true, Path.GetFullPath(exe + ext), exe + ext, prefix);
            return (false, null, exe, prefix);
        }
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        var exts = OperatingSystem.IsWindows() ? new[] { "", ".exe", ".cmd", ".bat" } : new[] { "" };
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var ext in exts)
            {
                var p = Path.Combine(dir.Trim(), exe + ext);
                if (File.Exists(p)) return (true, p, p, prefix);
            }
        return (false, null, exe, prefix);
    }
    public static List<string> Tokenize(string line)
    {
        var result = new List<string>(); var sb = new StringBuilder(); char? quote = null; bool has = false;
        for (int i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (quote.HasValue)
            {
                if (ch == quote.Value) quote = null;
                else if (ch == '\\' && i + 1 < line.Length && (line[i + 1] == quote.Value || line[i + 1] == '\\')) sb.Append(line[++i]);
                else sb.Append(ch);
            }
            else if (ch == '"' || ch == '\'') { quote = ch; has = true; }
            else if (char.IsWhiteSpace(ch)) { if (has || sb.Length > 0) { result.Add(sb.ToString()); sb.Clear(); has = false; } }
            else sb.Append(ch);
        }
        if (has || sb.Length > 0) result.Add(sb.ToString());
        return result;
    }
}

public sealed class Runner
{
    private readonly Db _db;
    public Runner(Db db) => _db = db;

    public async Task<RunItem> RunScriptAsync(ScriptItem script)
    {
        var settings = _db.GetSettings();
        var started = DateTime.Now; var sw = Stopwatch.StartNew();
        long runId;
        using (var c = _db.Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO runs(script_id,script_name,test_case_id,status,started_at) VALUES($sid,$name,$cid,'執行中',$st); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$sid", script.Id); cmd.Parameters.AddWithValue("$name", script.Name);
            cmd.Parameters.AddWithValue("$cid", (object?)script.TestCaseId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$st", started.ToString("yyyy-MM-dd HH:mm:ss"));
            runId = Convert.ToInt64(cmd.ExecuteScalar());
        }
        var steps = new List<RunStep>();
        var output = new StringBuilder(); var error = "";
        var resolved = CliResolver.Resolve(settings.PlaywrightCliPath);
        bool ok = true;
        if (!resolved.Found)
        {
            ok = false;
            error = $"找不到 playwright-cli 執行檔「{settings.PlaywrightCliPath}」。請先安裝 Node.js 20+，再執行：npm install -g @playwright/cli@latest，然後確認 playwright-cli --help 可用；或到「設定」頁指定 playwright-cli 的完整路徑。";
            output.AppendLine(error);
            steps.Add(InsertStep(runId, 1, "(偵測 playwright-cli)", null, "", error, 0, "失敗"));
        }
        else
        {
            var commands = BuildCommands(script, settings);
            if (commands.Count == 0)
            {
                ok = false; error = "腳本內容是空的，沒有可執行指令。";
                steps.Add(InsertStep(runId, 1, "(空腳本)", null, "", error, 0, "失敗"));
            }
            int order = 0;
            foreach (var (display, args) in commands)
            {
                order++;
                var step = await ExecuteStepAsync(runId, order, display, resolved.Exe, resolved.PrefixArgs.Concat(args).ToList(), settings);
                steps.Add(step);
                output.AppendLine($"$ {display}");
                if (!string.IsNullOrEmpty(step.Stdout)) output.AppendLine(step.Stdout.TrimEnd());
                if (!string.IsNullOrEmpty(step.Stderr)) output.AppendLine(step.Stderr.TrimEnd());
                output.AppendLine($"[exit code: {(step.ExitCode?.ToString() ?? "逾時/錯誤")}]");
                if (step.Status != "通過") { ok = false; error = step.Stderr; break; } // 失敗即停止後續指令
            }
        }
        sw.Stop();
        var status = ok ? "通過" : "失敗";
        using (var c = _db.Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "UPDATE runs SET status=$s, finished_at=$f, duration_ms=$d, output=$o, error=$e WHERE id=$id";
            cmd.Parameters.AddWithValue("$s", status);
            cmd.Parameters.AddWithValue("$f", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            cmd.Parameters.AddWithValue("$d", sw.ElapsedMilliseconds);
            cmd.Parameters.AddWithValue("$o", output.ToString());
            cmd.Parameters.AddWithValue("$e", error ?? "");
            cmd.Parameters.AddWithValue("$id", runId);
            cmd.ExecuteNonQuery();
        }
        return new RunItem(runId, script.Id, script.Name, script.TestCaseId, status,
            started.ToString("yyyy-MM-dd HH:mm:ss"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            sw.ElapsedMilliseconds, output.ToString(), error ?? "", steps);
    }

    private List<(string Display, List<string> Args)> BuildCommands(ScriptItem script, AppSettings settings)
    {
        var list = new List<(string, List<string>)>();
        if (string.Equals(script.ScriptType, "run-code", StringComparison.OrdinalIgnoreCase))
        {
            var code = Substitute(script.Content.Trim(), settings);
            if (code.Length > 0) list.Add(($"playwright-cli run-code \"{Truncate(code, 120)}\"", new List<string> { "run-code", code }));
            return list;
        }
        foreach (var raw in script.Content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            line = Substitute(line, settings);
            var tokens = CliResolver.Tokenize(line);
            if (tokens.Count > 0 && (tokens[0] == "playwright-cli" || tokens[0].EndsWith("playwright-cli.exe") || tokens[0].EndsWith("playwright-cli.cmd")))
                tokens.RemoveAt(0);
            if (tokens.Count == 0) continue;
            var displayArgs = line.StartsWith("playwright-cli") ? line["playwright-cli".Length..].Trim() : line;
            list.Add(($"playwright-cli {displayArgs}", tokens));
        }
        return list;
    }
    private static string Substitute(string s, AppSettings settings) =>
        s.Replace("{{BASE_URL}}", settings.BaseUrl ?? "").Replace("${BASE_URL}", settings.BaseUrl ?? "");
    private static string Truncate(string s, int n) => s.Length <= n ? s.Replace("\n", " ") : s[..n].Replace("\n", " ") + "…";

    private RunStep InsertStep(long runId, int order, string command, int? exit, string stdout, string stderr, long ms, string status)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO run_steps(run_id,step_order,command,exit_code,stdout,stderr,duration_ms,status) VALUES($r,$o,$cmd,$e,$out,$err,$d,$s); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$r", runId); cmd.Parameters.AddWithValue("$o", order);
        cmd.Parameters.AddWithValue("$cmd", command);
        cmd.Parameters.AddWithValue("$e", (object?)exit ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$out", stdout); cmd.Parameters.AddWithValue("$err", stderr);
        cmd.Parameters.AddWithValue("$d", ms); cmd.Parameters.AddWithValue("$s", status);
        var id = Convert.ToInt64(cmd.ExecuteScalar());
        return new RunStep(id, runId, order, command, exit, stdout, stderr, ms, status);
    }

    private async Task<RunStep> ExecuteStepAsync(long runId, int order, string display, string exe, List<string> args, AppSettings settings)
    {
        var sw = Stopwatch.StartNew();
        var workDir = string.IsNullOrWhiteSpace(settings.WorkingDirectory) ? Directory.GetCurrentDirectory() : settings.WorkingDirectory;
        if (!Directory.Exists(workDir))
            return InsertStep(runId, order, display, null, "", $"工作目錄不存在：{workDir}（請到設定頁修正）", 0, "失敗");
        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workDir,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        // Windows npm shim (.cmd/.bat) 需經 cmd.exe 啟動
        if (OperatingSystem.IsWindows() && (exe.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || exe.EndsWith(".bat", StringComparison.OrdinalIgnoreCase)))
        {
            psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            psi.ArgumentList.Add("/c"); psi.ArgumentList.Add(exe);
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        else
        {
            psi.FileName = exe;
            foreach (var a in args) psi.ArgumentList.Add(a);
        }
        if (!string.IsNullOrWhiteSpace(settings.BaseUrl)) psi.Environment["BASE_URL"] = settings.BaseUrl;
        foreach (var raw in (settings.EnvironmentVariables ?? "").Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            var idx = line.IndexOf('=');
            if (idx > 0) psi.Environment[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }
        try
        {
            using var proc = Process.Start(psi)!;
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 1, 3600)));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                sw.Stop();
                return InsertStep(runId, order, display, null, await Safe(outTask), $"執行逾時（{settings.TimeoutSeconds} 秒），已終止程序。", sw.ElapsedMilliseconds, "失敗");
            }
            sw.Stop();
            var stdout = await outTask; var stderr = await errTask;
            var status = proc.ExitCode == 0 ? "通過" : "失敗";
            return InsertStep(runId, order, display, proc.ExitCode, stdout, stderr, sw.ElapsedMilliseconds, status);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return InsertStep(runId, order, display, null, "", $"無法啟動 playwright-cli：{ex.Message}。請確認已安裝（npm install -g @playwright/cli@latest）或到設定頁指定正確路徑。", sw.ElapsedMilliseconds, "失敗");
        }
    }
    private static async Task<string> Safe(Task<string> t) { try { return await t.WaitAsync(TimeSpan.FromSeconds(2)); } catch { return ""; } }
}
