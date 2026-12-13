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

    public Task<RunItem> RunScriptAsync(ScriptItem script) => RunScriptAsync(script, null, null, default);

    /// <param name="variables">工作階段變數（如 PASSWORD/SECRET），只存在記憶體，寫入歷史前會遮罩實際值。</param>
    /// <param name="progress">即時輸出回呼（每步開始/完成）。</param>
    public async Task<RunItem> RunScriptAsync(ScriptItem script,
        IReadOnlyDictionary<string, string>? variables,
        Action<string>? progress,
        CancellationToken cancellationToken)
    {
        var settings = _db.GetSettings();
        var started = DateTime.Now; var sw = Stopwatch.StartNew();
        // Drafts have no persisted script row; their history still belongs to the case.
        long? persistedScriptId = script.Id > 0 ? script.Id : null;
        long runId;
        using (var c = _db.Open())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO runs(script_id,script_name,test_case_id,status,started_at) VALUES($sid,$name,$cid,'執行中',$st); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$sid", (object?)persistedScriptId ?? DBNull.Value); cmd.Parameters.AddWithValue("$name", script.Name);
            cmd.Parameters.AddWithValue("$cid", (object?)script.TestCaseId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$st", started.ToString("yyyy-MM-dd HH:mm:ss"));
            runId = Convert.ToInt64(cmd.ExecuteScalar());
        }
        var steps = new List<RunStep>();
        var output = new StringBuilder(); var error = "";
        var resolved = CliResolver.Resolve(settings.PlaywrightCliPath);
        bool ok = true;
        bool verified = false;
        var hasUnconverted = script.ScriptType != "run-code" && script.Content.Split('\n')
            .Any(line => line.TrimStart().StartsWith("# [未轉換]", StringComparison.Ordinal));
        var missingVars = new[] { "USERNAME", "PASSWORD", "SECRET" }
            .Where(v => script.Content.Contains("{{" + v + "}}") &&
                        (variables is null || !variables.TryGetValue(v, out var val) || string.IsNullOrEmpty(val)))
            .ToList();
        if (missingVars.Count > 0)
        {
            ok = false;
            error = $"腳本包含 {{{{{string.Join("}}、{{", missingVars)}}}}} 佔位符，但尚未提供工作階段變數。請先為案例選擇 Space 與帳號組，或在「工作階段變數」欄位輸入（不會存入資料庫），不要把真實密碼寫進腳本。";
            output.AppendLine(error);
            progress?.Invoke(error);
            steps.Add(InsertStep(runId, 1, "(檢查工作階段變數)", null, "", error, 0, "失敗"));
        }
        else if (!resolved.Found)
        {
            ok = false;
            error = $"找不到 playwright-cli 執行檔「{settings.PlaywrightCliPath}」。請先安裝 Node.js 20+，再執行：npm install -g @playwright/cli@latest，然後確認 playwright-cli --help 可用；或到「設定」頁指定 playwright-cli 的完整路徑。";
            output.AppendLine(error);
            steps.Add(InsertStep(runId, 1, "(偵測 playwright-cli)", null, "", error, 0, "失敗"));
        }
        else
        {
            var commands = BuildCommands(script, settings, variables);
            if (commands.Count == 0)
            {
                ok = false; error = "腳本內容是空的，沒有可執行指令。";
                steps.Add(InsertStep(runId, 1, "(空腳本)", null, "", error, 0, "失敗"));
            }
            int order = 0;
            foreach (var (display, args, expectedUrl) in commands)
            {
                order++;
                if (cancellationToken.IsCancellationRequested)
                {
                    ok = false; error = "使用者取消執行。";
                    steps.Add(InsertStep(runId, order, Redact(display, variables), null, "", error, 0, "已取消"));
                    output.AppendLine(error); progress?.Invoke(error);
                    break;
                }
                progress?.Invoke($"$ {Redact(display, variables)}");
                var step = await ExecuteStepAsync(runId, order, display, resolved.Exe, resolved.PrefixArgs.Concat(args).ToList(), settings, variables, cancellationToken, expectedUrl);
                steps.Add(step);
                output.AppendLine($"$ {Redact(display, variables)}");
                if (!string.IsNullOrEmpty(step.Stdout)) output.AppendLine(step.Stdout.TrimEnd());
                if (!string.IsNullOrEmpty(step.Stderr)) output.AppendLine(step.Stderr.TrimEnd());
                output.AppendLine($"[exit code: {(step.ExitCode?.ToString() ?? "逾時/錯誤")}]");
                progress?.Invoke(output.ToString().TrimEnd().Split('\n').Last());
                if (!string.IsNullOrEmpty(step.Stdout)) progress?.Invoke(Redact(step.Stdout.TrimEnd(), variables));
                if (!string.IsNullOrEmpty(step.Stderr)) progress?.Invoke(Redact(step.Stderr.TrimEnd(), variables));
                if (step.Status != "通過") { ok = false; error = step.Stderr; break; }
                verified |= expectedUrl is not null;
            }
        }
        sw.Stop();
        var status = cancellationToken.IsCancellationRequested ? "已取消"
            : !ok ? "失敗" : verified && !hasUnconverted ? "通過" : "待確認";
        if (status == "待確認")
        {
            error = hasUnconverted ? "有未轉換的錄製步驟，請補上或確認後移除註解。"
                : "指令已執行，但沒有執行 StageCase 可辨識的斷言（assert-url）。";
            output.AppendLine(error);
            progress?.Invoke(error);
        }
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
        return new RunItem(runId, persistedScriptId, script.Name, script.TestCaseId, status,
            started.ToString("yyyy-MM-dd HH:mm:ss"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            sw.ElapsedMilliseconds, output.ToString(), error ?? "", steps);
    }

    private List<(string Display, List<string> Args, string? ExpectedUrl)> BuildCommands(ScriptItem script, AppSettings settings, IReadOnlyDictionary<string, string>? variables)
    {
        var list = new List<(string, List<string>, string?)>();
        if (string.Equals(script.ScriptType, "run-code", StringComparison.OrdinalIgnoreCase))
        {
            var code = Substitute(script.Content.Trim(), settings, variables);
            if (code.Length > 0) list.Add(($"playwright-cli run-code \"{Truncate(code, 120)}\"", new List<string> { "run-code", code }, null));
            return list;
        }
        foreach (var raw in script.Content.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            line = Substitute(line, settings, variables);
            var tokens = CliResolver.Tokenize(line);
            if (tokens.Count > 0 && (tokens[0] == "playwright-cli" || tokens[0].EndsWith("playwright-cli.exe") || tokens[0].EndsWith("playwright-cli.cmd")))
                tokens.RemoveAt(0);
            if (tokens.Count == 0) continue;
            var displayArgs = line.StartsWith("playwright-cli") ? line["playwright-cli".Length..].Trim() : line;
            if (tokens[0] == "assert-url")
            {
                var expected = tokens.Count == 2 ? tokens[1] : "";
                list.Add(("assert-url (檢查目前頁面網址)", ["--raw", "eval", "location.href"], expected));
            }
            else list.Add(($"playwright-cli {displayArgs}", tokens, null));
        }
        return list;
    }
    private static string Substitute(string s, AppSettings settings, IReadOnlyDictionary<string, string>? variables)
    {
        // Space 的 DOMAIN/BASE_URL 優先於全域設定；未選 Space 時 fallback 全域 Base URL
        var domain = variables is not null && variables.TryGetValue("DOMAIN", out var d) && !string.IsNullOrEmpty(d)
            ? d : (settings.BaseUrl ?? "");
        var result = s.Replace("{{DOMAIN}}", domain)
                      .Replace("{{BASE_URL}}", domain)
                      .Replace("${BASE_URL}", domain);
        if (variables is not null)
            foreach (var (k, v) in variables)
                if (k is not ("DOMAIN" or "BASE_URL"))
                    result = result.Replace("{{" + k + "}}", v ?? "");
        return result;
    }

    /// <summary>把工作階段變數的實際值從顯示/歷史文字中遮罩，避免密碼落入 SQLite。</summary>
    internal static string Redact(string text, IReadOnlyDictionary<string, string>? variables)
    {
        if (string.IsNullOrEmpty(text) || variables is null) return text;
        var result = text;
        foreach (var (k, v) in variables)
            if (k is "PASSWORD" or "SECRET" && !string.IsNullOrEmpty(v))
                result = result.Replace(v, "{{" + k + "}}");
        return result;
    }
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

    private async Task<RunStep> ExecuteStepAsync(long runId, int order, string display, string exe, List<string> args, AppSettings settings, IReadOnlyDictionary<string, string>? variables, CancellationToken cancellationToken, string? expectedUrl)
    {
        var sw = Stopwatch.StartNew();
        display = Redact(display, variables);
        if (expectedUrl is not null && (!Uri.TryCreate(expectedUrl, UriKind.Absolute, out var expectedUri)
            || expectedUri.Scheme is not ("http" or "https")))
            return InsertStep(runId, order, display, null, "", "assert-url 需要一個完整的 HTTP(S) 網址。", 0, "失敗");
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
        var envDomain = variables is not null && variables.TryGetValue("DOMAIN", out var vd) && !string.IsNullOrEmpty(vd) ? vd : settings.BaseUrl;
        if (!string.IsNullOrWhiteSpace(envDomain)) { psi.Environment["BASE_URL"] = envDomain; psi.Environment["DOMAIN"] = envDomain; }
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
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(settings.TimeoutSeconds, 1, 3600)));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                sw.Stop();
                var cancelled = cancellationToken.IsCancellationRequested;
                return InsertStep(runId, order, display, null, expectedUrl is null ? Redact(await Safe(outTask), variables) : "",
                    cancelled ? "使用者取消執行，已終止程序。" : $"執行逾時（{settings.TimeoutSeconds} 秒），已終止程序。",
                    sw.ElapsedMilliseconds, cancelled ? "已取消" : "失敗");
            }
            sw.Stop();
            var rawOut = await outTask;
            var rawErr = await errTask;
            if (expectedUrl is not null)
            {
                var matched = proc.ExitCode == 0 && string.IsNullOrWhiteSpace(rawErr)
                    && UrlAssertionMatches(expectedUrl, rawOut);
                // URLs can contain session data; persist only the comparison result.
                return InsertStep(runId, order, display, proc.ExitCode, "",
                    matched ? "" : "網址斷言未通過，或瀏覽器沒有回傳可驗證的網址。",
                    sw.ElapsedMilliseconds, matched ? "通過" : "失敗");
            }
            var stdout = Redact(rawOut, variables); var stderr = Redact(rawErr, variables);
            var status = proc.ExitCode == 0 ? "通過" : "失敗";
            return InsertStep(runId, order, display, proc.ExitCode, stdout, stderr, sw.ElapsedMilliseconds, status);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return InsertStep(runId, order, display, null, "", $"無法啟動 playwright-cli：{ex.Message}。請確認已安裝（npm install -g @playwright/cli@latest）或到設定頁指定正確路徑。", sw.ElapsedMilliseconds, "失敗");
        }
    }
    internal static bool UrlAssertionMatches(string expected, string output)
    {
        var actual = output.Trim();
        if (actual.StartsWith('"'))
        {
            try { actual = System.Text.Json.JsonSerializer.Deserialize<string>(actual) ?? ""; }
            catch (System.Text.Json.JsonException) { return false; }
        }
        return string.Equals(expected, actual, StringComparison.Ordinal);
    }

    private static async Task<string> Safe(Task<string> t) { try { return await t.WaitAsync(TimeSpan.FromSeconds(2)); } catch { return ""; } }
}
