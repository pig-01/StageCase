using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Data.Sqlite;
using StageCase;

var noBrowser = args.Contains("--no-browser") || Environment.GetEnvironmentVariable("PTM_NO_BROWSER") == "1";
int? requestedPort = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--port" && i + 1 < args.Length && int.TryParse(args[i + 1], out var p)) requestedPort = p;
    else if (args[i].StartsWith("--port=") && int.TryParse(args[i]["--port=".Length..], out var p2)) requestedPort = p2;
}
if (requestedPort == null && int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var envPort)) requestedPort = envPort;

string ResolveDbPath()
{
    var overrideDir = Environment.GetEnvironmentVariable("PTM_DATA_DIR");
    if (!string.IsNullOrWhiteSpace(overrideDir))
        return Path.Combine(Path.GetFullPath(overrideDir), "stagecase.db");
    var processPath = Environment.ProcessPath ?? "";
    var exeDir = Path.GetFileNameWithoutExtension(processPath).Contains("StageCase", StringComparison.OrdinalIgnoreCase)
        ? Path.GetDirectoryName(processPath)!
        : AppContext.BaseDirectory;
    var primary = Path.Combine(exeDir, "data", "stagecase.db");
    try
    {
        Directory.CreateDirectory(Path.GetDirectoryName(primary)!);
        var probe = Path.Combine(Path.GetDirectoryName(primary)!, ".write-probe");
        File.WriteAllText(probe, "ok"); File.Delete(probe);
        return primary;
    }
    catch
    {
        var fallbackDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StageCase", "data");
        return Path.Combine(fallbackDir, "stagecase.db");
    }
}

var db = new Db(ResolveDbPath());
var runner = new Runner(db);

int PickPort()
{
    if (requestedPort.HasValue) return requestedPort.Value;
    foreach (var candidate in new[] { 5080, 5081, 5082, 5180, 5280 })
    {
        try { var l = new TcpListener(IPAddress.Loopback, candidate); l.Start(); l.Stop(); return candidate; }
        catch { }
    }
    var any = new TcpListener(IPAddress.Loopback, 0); any.Start();
    var port = ((IPEndPoint)any.LocalEndpoint).Port; any.Stop(); return port;
}
var port = PickPort();
var url = $"http://127.0.0.1:{port}";

var builder = WebApplication.CreateBuilder(args.Where(a => a != "--no-browser" && !a.StartsWith("--port")).ToArray());
builder.WebHost.UseUrls(url);
builder.Logging.SetMinimumLevel(LogLevel.Warning);
var app = builder.Build();

// ---------- helpers ----------
static string S(SqliteDataReader r, string col) => r[col] is DBNull ? "" : Convert.ToString(r[col]) ?? "";
static long L(SqliteDataReader r, string col) => Convert.ToInt64(r[col]);
static long? LN(SqliteDataReader r, string col) => r[col] is DBNull ? null : Convert.ToInt64(r[col]);
static bool HasCol(SqliteDataReader r, string col)
{
    for (int i = 0; i < r.FieldCount; i++) if (r.GetName(i) == col) return true;
    return false;
}
static TestCase ReadCase(SqliteDataReader r) => new(L(r, "id"), S(r, "title"), S(r, "description"), S(r, "priority"), S(r, "tags"), S(r, "status"), S(r, "created_at"), S(r, "updated_at"),
    HasCol(r, "script_count") && !(r["script_count"] is DBNull) ? Convert.ToInt32(r["script_count"]) : 0,
    HasCol(r, "space_id") ? LN(r, "space_id") : null,
    HasCol(r, "credential_id") ? LN(r, "credential_id") : null);
static ScriptItem ReadScript(SqliteDataReader r) => new(L(r, "id"), LN(r, "test_case_id"),
    HasCol(r, "case_title") && !(r["case_title"] is DBNull) ? S(r, "case_title") : null,
    S(r, "name"), S(r, "script_type"), S(r, "content"), S(r, "version_note"), S(r, "created_at"), S(r, "updated_at"));
static RunItem ReadRun(SqliteDataReader r) => new(L(r, "id"), LN(r, "script_id"), S(r, "script_name"), LN(r, "test_case_id"),
    S(r, "status"), S(r, "started_at"), r["finished_at"] is DBNull ? null : S(r, "finished_at"), L(r, "duration_ms"), S(r, "output"), S(r, "error"));

List<TestCase> QueryCases(string? search, string? status, string? priority)
{
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = """
      SELECT tc.*, (SELECT COUNT(*) FROM scripts s WHERE s.test_case_id=tc.id) AS script_count
      FROM test_cases tc WHERE 1=1
      """;
    if (!string.IsNullOrWhiteSpace(search)) { cmd.CommandText += " AND (tc.title LIKE $q OR tc.description LIKE $q OR tc.tags LIKE $q)"; cmd.Parameters.AddWithValue("$q", $"%{search.Trim()}%"); }
    if (!string.IsNullOrWhiteSpace(status)) { cmd.CommandText += " AND tc.status=$st"; cmd.Parameters.AddWithValue("$st", status); }
    if (!string.IsNullOrWhiteSpace(priority)) { cmd.CommandText += " AND tc.priority=$pr"; cmd.Parameters.AddWithValue("$pr", priority); }
    cmd.CommandText += " ORDER BY tc.id DESC";
    using var r = cmd.ExecuteReader(); var list = new List<TestCase>();
    while (r.Read()) list.Add(ReadCase(r));
    return list;
}
List<ScriptItem> QueryScripts(string? search, long? testCaseId)
{
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "SELECT s.*, tc.title AS case_title FROM scripts s LEFT JOIN test_cases tc ON tc.id=s.test_case_id WHERE 1=1";
    if (!string.IsNullOrWhiteSpace(search)) { cmd.CommandText += " AND (s.name LIKE $q OR s.content LIKE $q)"; cmd.Parameters.AddWithValue("$q", $"%{search.Trim()}%"); }
    if (testCaseId.HasValue) { cmd.CommandText += " AND s.test_case_id=$cid"; cmd.Parameters.AddWithValue("$cid", testCaseId.Value); }
    cmd.CommandText += " ORDER BY s.id DESC";
    using var r = cmd.ExecuteReader(); var list = new List<ScriptItem>();
    while (r.Read()) list.Add(ReadScript(r));
    return list;
}
ScriptItem? GetScript(long id) => QueryScripts(null, null).FirstOrDefault(s => s.Id == id);
List<RunItem> QueryRuns(int limit = 100)
{
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "SELECT * FROM runs ORDER BY id DESC LIMIT $lim";
    cmd.Parameters.AddWithValue("$lim", limit);
    using var r = cmd.ExecuteReader(); var list = new List<RunItem>();
    while (r.Read()) list.Add(ReadRun(r));
    return list;
}

// ---------- routes ----------
app.MapGet("/", () => Results.Content(Ui.Html, "text/html; charset=utf-8"));

app.MapGet("/api/health", () =>
{
    var settings = db.GetSettings();
    var resolved = CliResolver.Resolve(settings.PlaywrightCliPath);
    return Results.Json(new
    {
        status = "ok",
        dbPath = db.DbPath,
        playwrightCli = new { configured = settings.PlaywrightCliPath, detected = resolved.Found, resolvedPath = resolved.Resolved },
        version = "1.0.0",
        time = Db.Now()
    });
});

app.MapGet("/api/dashboard", () =>
{
    using var c = db.Open();
    long Count(string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar()); }
    return Results.Json(new
    {
        caseCount = Count("SELECT COUNT(*) FROM test_cases"),
        scriptCount = Count("SELECT COUNT(*) FROM scripts"),
        runCount = Count("SELECT COUNT(*) FROM runs"),
        passCount = Count("SELECT COUNT(*) FROM runs WHERE status='通過'"),
        failCount = Count("SELECT COUNT(*) FROM runs WHERE status='失敗'"),
        recentRuns = QueryRuns(10)
    });
});

app.MapGet("/api/cases", (string? search, string? status, string? priority) => Results.Json(QueryCases(search, status, priority)));
app.MapPost("/api/cases", (TestCaseInput input) =>
{
    if (string.IsNullOrWhiteSpace(input.Title)) return Results.Json(new { error = "標題不可空白" }, statusCode: 400);
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "INSERT INTO test_cases(title,description,priority,tags,status,created_at,updated_at) VALUES($t,$d,$p,$tg,$s,$n,$n); SELECT last_insert_rowid();";
    cmd.Parameters.AddWithValue("$t", input.Title.Trim()); cmd.Parameters.AddWithValue("$d", input.Description ?? "");
    cmd.Parameters.AddWithValue("$p", string.IsNullOrWhiteSpace(input.Priority) ? "中" : input.Priority);
    cmd.Parameters.AddWithValue("$tg", input.Tags ?? ""); cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(input.Status) ? "啟用" : input.Status);
    cmd.Parameters.AddWithValue("$n", Db.Now());
    var id = Convert.ToInt64(cmd.ExecuteScalar());
    return Results.Json(QueryCases(null, null, null).First(x => x.Id == id), statusCode: 201);
});
app.MapPut("/api/cases/{id:long}", (long id, TestCaseInput input) =>
{
    if (string.IsNullOrWhiteSpace(input.Title)) return Results.Json(new { error = "標題不可空白" }, statusCode: 400);
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "UPDATE test_cases SET title=$t,description=$d,priority=$p,tags=$tg,status=$s,updated_at=$n WHERE id=$id";
    cmd.Parameters.AddWithValue("$t", input.Title.Trim()); cmd.Parameters.AddWithValue("$d", input.Description ?? "");
    cmd.Parameters.AddWithValue("$p", string.IsNullOrWhiteSpace(input.Priority) ? "中" : input.Priority);
    cmd.Parameters.AddWithValue("$tg", input.Tags ?? ""); cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(input.Status) ? "啟用" : input.Status);
    cmd.Parameters.AddWithValue("$n", Db.Now()); cmd.Parameters.AddWithValue("$id", id);
    if (cmd.ExecuteNonQuery() == 0) return Results.Json(new { error = "找不到此案例" }, statusCode: 404);
    return Results.Json(QueryCases(null, null, null).First(x => x.Id == id));
});
app.MapDelete("/api/cases/{id:long}", (long id) =>
{
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "DELETE FROM test_cases WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
    return cmd.ExecuteNonQuery() == 0 ? Results.Json(new { error = "找不到此案例" }, statusCode: 404) : Results.Json(new { ok = true });
});

app.MapGet("/api/scripts", (string? search, long? testCaseId) => Results.Json(QueryScripts(search, testCaseId)));
app.MapPost("/api/scripts", (ScriptInput input) =>
{
    if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Content))
        return Results.Json(new { error = "腳本名稱與內容不可空白" }, statusCode: 400);
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "INSERT INTO scripts(test_case_id,name,script_type,content,version_note,created_at,updated_at) VALUES($cid,$n,$t,$ct,$v,$now,$now); SELECT last_insert_rowid();";
    cmd.Parameters.AddWithValue("$cid", (object?)input.TestCaseId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$n", input.Name.Trim());
    cmd.Parameters.AddWithValue("$t", input.ScriptType == "run-code" ? "run-code" : "cli");
    cmd.Parameters.AddWithValue("$ct", input.Content); cmd.Parameters.AddWithValue("$v", input.VersionNote ?? "");
    cmd.Parameters.AddWithValue("$now", Db.Now());
    try { var id = Convert.ToInt64(cmd.ExecuteScalar()); return Results.Json(GetScript(id), statusCode: 201); }
    catch (SqliteException ex) { return Results.Json(new { error = $"儲存失敗（關聯案例可能不存在）：{ex.Message}" }, statusCode: 400); }
});
app.MapPut("/api/scripts/{id:long}", (long id, ScriptInput input) =>
{
    if (string.IsNullOrWhiteSpace(input.Name) || string.IsNullOrWhiteSpace(input.Content))
        return Results.Json(new { error = "腳本名稱與內容不可空白" }, statusCode: 400);
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "UPDATE scripts SET test_case_id=$cid,name=$n,script_type=$t,content=$ct,version_note=$v,updated_at=$now WHERE id=$id";
    cmd.Parameters.AddWithValue("$cid", (object?)input.TestCaseId ?? DBNull.Value);
    cmd.Parameters.AddWithValue("$n", input.Name.Trim());
    cmd.Parameters.AddWithValue("$t", input.ScriptType == "run-code" ? "run-code" : "cli");
    cmd.Parameters.AddWithValue("$ct", input.Content); cmd.Parameters.AddWithValue("$v", input.VersionNote ?? "");
    cmd.Parameters.AddWithValue("$now", Db.Now()); cmd.Parameters.AddWithValue("$id", id);
    try
    {
        if (cmd.ExecuteNonQuery() == 0) return Results.Json(new { error = "找不到此腳本" }, statusCode: 404);
        return Results.Json(GetScript(id));
    }
    catch (SqliteException ex) { return Results.Json(new { error = $"儲存失敗（關聯案例可能不存在）：{ex.Message}" }, statusCode: 400); }
});
app.MapDelete("/api/scripts/{id:long}", (long id) =>
{
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "DELETE FROM scripts WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
    return cmd.ExecuteNonQuery() == 0 ? Results.Json(new { error = "找不到此腳本" }, statusCode: 404) : Results.Json(new { ok = true });
});

app.MapPost("/api/scripts/{id:long}/run", async (long id) =>
{
    var script = GetScript(id);
    if (script == null) return Results.Json(new { error = "找不到此腳本" }, statusCode: 404);
    var run = await runner.RunScriptAsync(script);
    return Results.Json(run);
});

app.MapGet("/api/runs", () => Results.Json(QueryRuns()));
app.MapGet("/api/runs/{id:long}", (long id) =>
{
    var run = QueryRuns(10000).FirstOrDefault(r => r.Id == id);
    if (run == null) return Results.Json(new { error = "找不到此執行紀錄" }, statusCode: 404);
    using var c = db.Open(); using var cmd = c.CreateCommand();
    cmd.CommandText = "SELECT * FROM run_steps WHERE run_id=$id ORDER BY step_order";
    cmd.Parameters.AddWithValue("$id", id);
    using var r = cmd.ExecuteReader(); var steps = new List<RunStep>();
    while (r.Read()) steps.Add(new RunStep(L(r, "id"), L(r, "run_id"), Convert.ToInt32(r["step_order"]), S(r, "command"),
        r["exit_code"] is DBNull ? null : Convert.ToInt32(r["exit_code"]), S(r, "stdout"), S(r, "stderr"), L(r, "duration_ms"), S(r, "status")));
    return Results.Json(run with { Steps = steps });
});

app.MapGet("/api/settings", () => Results.Json(db.GetSettings()));
app.MapPut("/api/settings", (AppSettings input) => { db.SaveSettings(input); return Results.Json(db.GetSettings()); });

app.MapGet("/api/export", () => Results.Json(new ExportData(Db.Now(), QueryCases(null, null, null), QueryScripts(null, null))));
app.MapPost("/api/import", (ImportData input) =>
{
    var caseMap = new Dictionary<long, long>(); int importedCases = 0, importedScripts = 0;
    using var c = db.Open(); using var tx = c.BeginTransaction();
    foreach (var tc in input.TestCases ?? new())
    {
        if (string.IsNullOrWhiteSpace(tc.Title)) continue;
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO test_cases(title,description,priority,tags,status,created_at,updated_at) VALUES($t,$d,$p,$tg,$s,$n,$n); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$t", tc.Title); cmd.Parameters.AddWithValue("$d", tc.Description ?? "");
        cmd.Parameters.AddWithValue("$p", string.IsNullOrWhiteSpace(tc.Priority) ? "中" : tc.Priority);
        cmd.Parameters.AddWithValue("$tg", tc.Tags ?? ""); cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(tc.Status) ? "啟用" : tc.Status);
        cmd.Parameters.AddWithValue("$n", Db.Now());
        caseMap[tc.Id] = Convert.ToInt64(cmd.ExecuteScalar()); importedCases++;
    }
    foreach (var s in input.Scripts ?? new())
    {
        if (string.IsNullOrWhiteSpace(s.Name)) continue;
        long? newCaseId = s.TestCaseId.HasValue && caseMap.TryGetValue(s.TestCaseId.Value, out var nid) ? nid : null;
        using var cmd = c.CreateCommand(); cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO scripts(test_case_id,name,script_type,content,version_note,created_at,updated_at) VALUES($cid,$n,$t,$ct,$v,$now,$now)";
        cmd.Parameters.AddWithValue("$cid", (object?)newCaseId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", s.Name); cmd.Parameters.AddWithValue("$t", s.ScriptType == "run-code" ? "run-code" : "cli");
        cmd.Parameters.AddWithValue("$ct", s.Content ?? ""); cmd.Parameters.AddWithValue("$v", s.VersionNote ?? "");
        cmd.Parameters.AddWithValue("$now", Db.Now());
        cmd.ExecuteNonQuery(); importedScripts++;
    }
    tx.Commit();
    return Results.Json(new { ok = true, importedCases, importedScripts });
});

Console.WriteLine("StageCase — Playwright 測試案例管理系統已啟動");
Console.WriteLine($"  網址：{url}");
Console.WriteLine($"  資料庫：{db.DbPath}");
Console.WriteLine("  按 Ctrl+C 結束。");

if (!noBrowser)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", url);
            else Process.Start("xdg-open", url);
        }
        catch { Console.WriteLine($"無法自動開啟瀏覽器，請手動開啟 {url}"); }
    });
}
app.Run();
