using Microsoft.Data.Sqlite;

namespace StageCase;

public sealed class Db
{
    public string DbPath { get; }
    private readonly string _connStr;
    public Db(string dbPath)
    {
        DbPath = dbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Shared }.ToString();
        Initialize();
    }
    public SqliteConnection Open()
    {
        var c = new SqliteConnection(_connStr);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }
    private void Initialize()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = """
        CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS test_cases(
          id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL, description TEXT NOT NULL DEFAULT '',
          priority TEXT NOT NULL DEFAULT '中', tags TEXT NOT NULL DEFAULT '', status TEXT NOT NULL DEFAULT '啟用',
          created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS scripts(
          id INTEGER PRIMARY KEY AUTOINCREMENT, test_case_id INTEGER NULL REFERENCES test_cases(id) ON DELETE SET NULL,
          name TEXT NOT NULL, script_type TEXT NOT NULL DEFAULT 'cli', content TEXT NOT NULL DEFAULT '',
          version_note TEXT NOT NULL DEFAULT '', created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS runs(
          id INTEGER PRIMARY KEY AUTOINCREMENT, script_id INTEGER NULL REFERENCES scripts(id) ON DELETE SET NULL,
          script_name TEXT NOT NULL, test_case_id INTEGER NULL, status TEXT NOT NULL,
          started_at TEXT NOT NULL, finished_at TEXT NULL, duration_ms INTEGER NOT NULL DEFAULT 0,
          output TEXT NOT NULL DEFAULT '', error TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS run_steps(
          id INTEGER PRIMARY KEY AUTOINCREMENT, run_id INTEGER NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
          step_order INTEGER NOT NULL, command TEXT NOT NULL, exit_code INTEGER NULL,
          stdout TEXT NOT NULL DEFAULT '', stderr TEXT NOT NULL DEFAULT '', duration_ms INTEGER NOT NULL DEFAULT 0, status TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
        INSERT INTO meta(key,value) VALUES('schema_version','1') ON CONFLICT(key) DO UPDATE SET value='1';
        """;
        cmd.ExecuteNonQuery();
        // defaults
        SetSettingIfMissing(c, "playwrightCliPath", "playwright-cli");
        SetSettingIfMissing(c, "baseUrl", "");
        SetSettingIfMissing(c, "workingDirectory", "");
        SetSettingIfMissing(c, "timeoutSeconds", "60");
        SetSettingIfMissing(c, "environmentVariables", "");
        SeedIfEmpty(c);
    }
    private static void SetSettingIfMissing(SqliteConnection c, string k, string v)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO settings(key,value) VALUES($k,$v)";
        cmd.Parameters.AddWithValue("$k", k); cmd.Parameters.AddWithValue("$v", v);
        cmd.ExecuteNonQuery();
    }
    private void SeedIfEmpty(SqliteConnection c)
    {
        using var check = c.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM test_cases";
        if (Convert.ToInt64(check.ExecuteScalar()) > 0) return;
        var now = Now();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO test_cases(title,description,priority,tags,status,created_at,updated_at) VALUES($t,$d,'高','範例,smoke','啟用',$n,$n); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$t", "範例：開啟 Playwright 官網並截圖");
        cmd.Parameters.AddWithValue("$d", "首次啟動自動建立的範例案例。執行前請先安裝 playwright-cli（npm install -g @playwright/cli@latest）。腳本逐行執行，# 開頭為註解。可用 {{BASE_URL}} 帶入設定中的 Base URL。");
        cmd.Parameters.AddWithValue("$n", now);
        var caseId = Convert.ToInt64(cmd.ExecuteScalar());
        using var s = c.CreateCommand();
        s.CommandText = "INSERT INTO scripts(test_case_id,name,script_type,content,version_note,created_at,updated_at) VALUES($cid,$name,'cli',$content,'v1 範例',$n,$n)";
        s.Parameters.AddWithValue("$cid", caseId);
        s.Parameters.AddWithValue("$name", "範例 playwright-cli 腳本");
        s.Parameters.AddWithValue("$content", "# 範例：每行是一條 playwright-cli 指令（可寫或不寫 playwright-cli 前綴）\nopen https://playwright.dev\nsnapshot\nscreenshot\nclose");
        s.Parameters.AddWithValue("$n", now);
        s.ExecuteNonQuery();
    }
    public static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    public AppSettings GetSettings()
    {
        using var c = Open();
        string Get(string k, string def = "")
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
            cmd.Parameters.AddWithValue("$k", k);
            return cmd.ExecuteScalar() as string ?? def;
        }
        int.TryParse(Get("timeoutSeconds", "60"), out var t);
        if (t <= 0) t = 60;
        return new AppSettings(Get("playwrightCliPath", "playwright-cli"), Get("baseUrl"), Get("workingDirectory"), t, Get("environmentVariables"));
    }
    public void SaveSettings(AppSettings s)
    {
        using var c = Open();
        void Set(string k, string v)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v";
            cmd.Parameters.AddWithValue("$k", k); cmd.Parameters.AddWithValue("$v", v ?? "");
            cmd.ExecuteNonQuery();
        }
        Set("playwrightCliPath", string.IsNullOrWhiteSpace(s.PlaywrightCliPath) ? "playwright-cli" : s.PlaywrightCliPath.Trim());
        Set("baseUrl", s.BaseUrl ?? ""); Set("workingDirectory", s.WorkingDirectory ?? "");
        Set("timeoutSeconds", Math.Clamp(s.TimeoutSeconds, 1, 3600).ToString());
        Set("environmentVariables", s.EnvironmentVariables ?? "");
    }
}
