using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StageCase;

public sealed class Db
{
    public string DbPath { get; }
    private readonly string _connStr;
    private readonly SecretProtector _protector;
    public Db(string dbPath)
    {
        DbPath = dbPath;
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connStr = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate, Cache = SqliteCacheMode.Shared }.ToString();
        _protector = new SecretProtector(Path.Combine(Path.GetDirectoryName(dbPath)!, ".stagecase-key"));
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
        CREATE TABLE IF NOT EXISTS case_groups(
          id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, name_key TEXT NOT NULL UNIQUE);
        CREATE TABLE IF NOT EXISTS case_group_memberships(
          case_id INTEGER PRIMARY KEY REFERENCES test_cases(id) ON DELETE CASCADE,
          group_id INTEGER NOT NULL REFERENCES case_groups(id) ON DELETE CASCADE);
        CREATE INDEX IF NOT EXISTS ix_case_group_memberships_group ON case_group_memberships(group_id);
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
        CREATE TABLE IF NOT EXISTS batch_runs(
          id INTEGER PRIMARY KEY AUTOINCREMENT, space_id INTEGER NULL REFERENCES spaces(id) ON DELETE SET NULL,
          space_name TEXT NOT NULL DEFAULT '', domain TEXT NOT NULL DEFAULT '',
          started_at TEXT NOT NULL, finished_at TEXT NULL, status TEXT NOT NULL DEFAULT '執行中',
          total_cases INTEGER NOT NULL DEFAULT 0, passed_cases INTEGER NOT NULL DEFAULT 0,
          failed_cases INTEGER NOT NULL DEFAULT 0, cancelled_cases INTEGER NOT NULL DEFAULT 0,
          duration_ms INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS batch_run_items(
          id INTEGER PRIMARY KEY AUTOINCREMENT, batch_run_id INTEGER NOT NULL REFERENCES batch_runs(id) ON DELETE CASCADE,
          test_case_id INTEGER NULL, case_title TEXT NOT NULL DEFAULT '', credential_label TEXT NOT NULL DEFAULT '',
          script_id INTEGER NULL, script_name TEXT NOT NULL DEFAULT '', run_id INTEGER NULL REFERENCES runs(id) ON DELETE SET NULL,
          result TEXT NOT NULL, duration_ms INTEGER NOT NULL DEFAULT 0, note TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS spaces(
          id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, domain TEXT NOT NULL DEFAULT '',
          description TEXT NOT NULL DEFAULT '', created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
        CREATE TABLE IF NOT EXISTS space_credentials(
          id INTEGER PRIMARY KEY AUTOINCREMENT, space_id INTEGER NOT NULL REFERENCES spaces(id) ON DELETE CASCADE,
          label TEXT NOT NULL, username TEXT NOT NULL DEFAULT '', password_encrypted TEXT NOT NULL DEFAULT '',
          created_at TEXT NOT NULL, updated_at TEXT NOT NULL);
        INSERT INTO meta(key,value) VALUES('schema_version','1') ON CONFLICT(key) DO UPDATE SET value='1';
        """;
        cmd.ExecuteNonQuery();
        // migration：舊資料庫補上案例的 Space/帳號組欄位（不破壞舊資料）
        EnsureColumn(c, "test_cases", "space_id", "INTEGER NULL REFERENCES spaces(id) ON DELETE SET NULL");
        EnsureColumn(c, "test_cases", "credential_id", "INTEGER NULL REFERENCES space_credentials(id) ON DELETE SET NULL");
        EnsureColumn(c, "test_cases", "sync_key", "TEXT NOT NULL DEFAULT ''");
        EnsureColumn(c, "spaces", "sync_key", "TEXT NOT NULL DEFAULT ''");
        // defaults
        SetSettingIfMissing(c, "playwrightCliPath", "playwright-cli");
        SetSettingIfMissing(c, "baseUrl", "");
        SetSettingIfMissing(c, "workingDirectory", "");
        SetSettingIfMissing(c, "timeoutSeconds", "60");
        SetSettingIfMissing(c, "environmentVariables", "");
        SeedIfEmpty(c);
    }
    public List<CaseGroup> QueryCaseGroups()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = """
            SELECT g.id, g.name, COUNT(m.case_id)
            FROM case_groups g LEFT JOIN case_group_memberships m ON m.group_id = g.id
            GROUP BY g.id, g.name ORDER BY g.name_key, g.id
            """;
        using var reader = cmd.ExecuteReader();
        var groups = new List<CaseGroup>();
        while (reader.Read()) groups.Add(new(reader.GetInt64(0), reader.GetString(1), checked((int)reader.GetInt64(2))));
        return groups;
    }

    public Dictionary<long, long> QueryCaseGroupsByCase()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT case_id, group_id FROM case_group_memberships";
        using var reader = cmd.ExecuteReader();
        var memberships = new Dictionary<long, long>();
        while (reader.Read()) memberships.Add(reader.GetInt64(0), reader.GetInt64(1));
        return memberships;
    }

    public long SaveCaseGroup(string name, long? groupId = null)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80 || name.Any(char.IsControl))
            throw new ArgumentException("群組名稱須為 1 到 80 個字元。");
        var key = name.Normalize().ToUpperInvariant();
        if (key is "全部案例" or "未分群")
            throw new ArgumentException("請使用不同的名稱，這是系統保留的篩選項目。");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = groupId.HasValue
            ? "UPDATE case_groups SET name = $name, name_key = $key WHERE id = $id RETURNING id"
            : "INSERT INTO case_groups(name, name_key) VALUES ($name, $key) RETURNING id";
        cmd.Parameters.AddWithValue("$name", name);
        cmd.Parameters.AddWithValue("$key", key);
        if (groupId.HasValue) cmd.Parameters.AddWithValue("$id", groupId.Value);
        try
        {
            return cmd.ExecuteScalar() is long id ? id : throw new InvalidOperationException("此群組已不存在。");
        }
        catch (SqliteException ex) when (ex.SqliteExtendedErrorCode == 2067)
        {
            throw new ArgumentException("這個群組名稱已存在。", ex);
        }
    }

    public bool DeleteCaseGroup(long groupId)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        // Cascade only the membership rows. Cases and their scripts are independent of the group.
        cmd.CommandText = "DELETE FROM case_groups WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", groupId);
        return cmd.ExecuteNonQuery() > 0;
    }

    public void SetCaseGroup(long caseId, long? groupId)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = groupId.HasValue
            ? """
              INSERT INTO case_group_memberships(case_id, group_id) VALUES ($case, $group)
              ON CONFLICT(case_id) DO UPDATE SET group_id = excluded.group_id
              """
            : "DELETE FROM case_group_memberships WHERE case_id = $case";
        cmd.Parameters.AddWithValue("$case", caseId);
        if (groupId.HasValue) cmd.Parameters.AddWithValue("$group", groupId.Value);
        cmd.ExecuteNonQuery();
    }

    private static void EnsureColumn(SqliteConnection c, string table, string column, string definition)
    {
        using var check = c.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table})";
        using var r = check.ExecuteReader();
        while (r.Read()) if (Convert.ToString(r["name"]) == column) return;
        r.Close();
        using var alter = c.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition}";
        alter.ExecuteNonQuery();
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
        long? spaceId = null; long? credentialId = null;
        using (var sp = c.CreateCommand())
        {
            sp.CommandText = "SELECT COUNT(*) FROM spaces";
            if (Convert.ToInt64(sp.ExecuteScalar()) == 0)
            {
                using var ins = c.CreateCommand();
                ins.CommandText = "INSERT INTO spaces(name,domain,description,created_at,updated_at) VALUES('範例環境','https://example.com','範例 Space：公用 Domain 與帳號組在此設定，腳本用 {{DOMAIN}}、{{USERNAME}}、{{PASSWORD}} 帶入。',$n,$n); SELECT last_insert_rowid();";
                ins.Parameters.AddWithValue("$n", now);
                spaceId = Convert.ToInt64(ins.ExecuteScalar());
                using var cred = c.CreateCommand();
                cred.CommandText = "INSERT INTO space_credentials(space_id,label,username,password_encrypted,created_at,updated_at) VALUES($sid,'示範帳號','demo@example.com',$pw,$n,$n); SELECT last_insert_rowid();";
                cred.Parameters.AddWithValue("$sid", spaceId.Value);
                // 示範密碼（非真實帳密），請在 Spaces 分頁改成你的測試帳號
                cred.Parameters.AddWithValue("$pw", _protector.Protect("demo-password"));
                cred.Parameters.AddWithValue("$n", now);
                credentialId = Convert.ToInt64(cred.ExecuteScalar());
            }
        }
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO test_cases(title,description,priority,tags,status,created_at,updated_at,space_id,credential_id) VALUES($t,$d,'高','範例,smoke','啟用',$n,$n,$sid,$cid); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$sid", (object?)spaceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cid", (object?)credentialId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", "範例：開啟 Playwright 官網並截圖");
        cmd.Parameters.AddWithValue("$d", "首次啟動自動建立的範例案例。執行前請先安裝 playwright-cli（npm install -g @playwright/cli@latest）。腳本逐行執行，# 開頭為註解。已關聯範例 Space，可用 {{DOMAIN}}、{{USERNAME}}、{{PASSWORD}} 帶入公用 Domain 與帳號組。");
        cmd.Parameters.AddWithValue("$n", now);
        var caseId = Convert.ToInt64(cmd.ExecuteScalar());
        using var s = c.CreateCommand();
        s.CommandText = "INSERT INTO scripts(test_case_id,name,script_type,content,version_note,created_at,updated_at) VALUES($cid,$name,'cli',$content,'v1 範例',$n,$n)";
        s.Parameters.AddWithValue("$cid", caseId);
        s.Parameters.AddWithValue("$name", "範例 playwright-cli 腳本");
        s.Parameters.AddWithValue("$content", "# 範例：每行是一條 playwright-cli 指令（可寫或不寫 playwright-cli 前綴）\n# {{DOMAIN}} 來自案例所選 Space，帳密用 {{USERNAME}} / {{PASSWORD}}\nopen {{DOMAIN}}\nsnapshot\nscreenshot\nclose");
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

    // ---------- 共用資料存取（GUI 與網頁版共用同一 schema） ----------
    public static string ResolveDefaultPath()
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

    private static string S(SqliteDataReader r, string col) => r[col] is DBNull ? "" : Convert.ToString(r[col]) ?? "";
    private static long L(SqliteDataReader r, string col) => Convert.ToInt64(r[col]);
    private static long? LN(SqliteDataReader r, string col) => r[col] is DBNull ? null : Convert.ToInt64(r[col]);
    private static bool HasCol(SqliteDataReader r, string col)
    {
        for (int i = 0; i < r.FieldCount; i++) if (r.GetName(i) == col) return true;
        return false;
    }
    private static TestCase ReadCase(SqliteDataReader r) => new(L(r, "id"), S(r, "title"), S(r, "description"), S(r, "priority"), S(r, "tags"), S(r, "status"), S(r, "created_at"), S(r, "updated_at"),
        HasCol(r, "script_count") && !(r["script_count"] is DBNull) ? Convert.ToInt32(r["script_count"]) : 0,
        HasCol(r, "space_id") ? LN(r, "space_id") : null,
        HasCol(r, "credential_id") ? LN(r, "credential_id") : null);
    private static ScriptItem ReadScript(SqliteDataReader r) => new(L(r, "id"), LN(r, "test_case_id"),
        HasCol(r, "case_title") && !(r["case_title"] is DBNull) ? S(r, "case_title") : null,
        S(r, "name"), S(r, "script_type"), S(r, "content"), S(r, "version_note"), S(r, "created_at"), S(r, "updated_at"));
    private static RunItem ReadRun(SqliteDataReader r) => new(L(r, "id"), LN(r, "script_id"), S(r, "script_name"), LN(r, "test_case_id"),
        S(r, "status"), S(r, "started_at"), r["finished_at"] is DBNull ? null : S(r, "finished_at"), L(r, "duration_ms"), S(r, "output"), S(r, "error"));

    public List<TestCase> QueryCases(string? search = null, string? status = null, string? priority = null)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT tc.*, (SELECT COUNT(*) FROM scripts s WHERE s.test_case_id=tc.id) AS script_count FROM test_cases tc WHERE 1=1";
        if (!string.IsNullOrWhiteSpace(search)) { cmd.CommandText += " AND (tc.title LIKE $q OR tc.description LIKE $q OR tc.tags LIKE $q)"; cmd.Parameters.AddWithValue("$q", $"%{search.Trim()}%"); }
        if (!string.IsNullOrWhiteSpace(status)) { cmd.CommandText += " AND tc.status=$st"; cmd.Parameters.AddWithValue("$st", status); }
        if (!string.IsNullOrWhiteSpace(priority)) { cmd.CommandText += " AND tc.priority=$pr"; cmd.Parameters.AddWithValue("$pr", priority); }
        cmd.CommandText += " ORDER BY tc.id DESC";
        using var r = cmd.ExecuteReader(); var list = new List<TestCase>();
        while (r.Read()) list.Add(ReadCase(r));
        return list;
    }

    private (long? SpaceId, long? CredentialId) ValidateCaseSpace(TestCaseInput input)
    {
        if (!input.SpaceId.HasValue) return (null, null);
        var space = QuerySpaces().FirstOrDefault(x => x.Id == input.SpaceId.Value)
            ?? throw new ArgumentException("所選 Space 不存在，請重新選擇。");
        if (!input.CredentialId.HasValue) return (space.Id, null);
        var cred = QueryCredentials(space.Id).FirstOrDefault(x => x.Id == input.CredentialId.Value)
            ?? throw new ArgumentException("所選帳號組不屬於此 Space，請重新選擇帳號組。");
        return (space.Id, cred.Id);
    }

    public long CreateCase(TestCaseInput input)
    {
        using var c = Open();
        return CreateCase(c, null, input);
    }

    private long CreateCase(SqliteConnection c, SqliteTransaction? tx, TestCaseInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Title)) throw new ArgumentException("標題不可空白");
        var (spaceId, credentialId) = tx is null ? ValidateCaseSpace(input) : (input.SpaceId, input.CredentialId);
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO test_cases(title,description,priority,tags,status,created_at,updated_at,space_id,credential_id) VALUES($t,$d,$p,$tg,$s,$n,$n,$sid,$cid); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$sid", (object?)spaceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cid", (object?)credentialId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", input.Title.Trim()); cmd.Parameters.AddWithValue("$d", input.Description ?? "");
        cmd.Parameters.AddWithValue("$p", string.IsNullOrWhiteSpace(input.Priority) ? "中" : input.Priority);
        cmd.Parameters.AddWithValue("$tg", input.Tags ?? ""); cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(input.Status) ? "啟用" : input.Status);
        cmd.Parameters.AddWithValue("$n", Now());
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public bool UpdateCase(long id, TestCaseInput input)
    {
        using var c = Open();
        return UpdateCase(c, null, id, input);
    }

    private bool UpdateCase(SqliteConnection c, SqliteTransaction? tx, long id, TestCaseInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Title)) throw new ArgumentException("標題不可空白");
        var (spaceId, credentialId) = tx is null ? ValidateCaseSpace(input) : (input.SpaceId, input.CredentialId);
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "UPDATE test_cases SET title=$t,description=$d,priority=$p,tags=$tg,status=$s,updated_at=$n,space_id=$sid,credential_id=$cid WHERE id=$id";
        cmd.Parameters.AddWithValue("$sid", (object?)spaceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$cid", (object?)credentialId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$t", input.Title.Trim()); cmd.Parameters.AddWithValue("$d", input.Description ?? "");
        cmd.Parameters.AddWithValue("$p", string.IsNullOrWhiteSpace(input.Priority) ? "中" : input.Priority);
        cmd.Parameters.AddWithValue("$tg", input.Tags ?? ""); cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(input.Status) ? "啟用" : input.Status);
        cmd.Parameters.AddWithValue("$n", Now()); cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    internal long SaveImportedCase(long? existingId, TestCaseInput input, string syncKey, bool newCopy,
        IReadOnlyList<ScriptInput> scripts)
    {
        var (spaceId, credentialId) = ValidateCaseSpace(input);
        input = input with { SpaceId = spaceId, CredentialId = credentialId };
        using var c = Open();
        using var tx = c.BeginTransaction();
        long id;
        if (existingId is long existing)
        {
            if (!UpdateCase(c, tx, existing, input))
                throw new InvalidOperationException("案例已不存在，請重新匯入。");
            id = existing;
            using var delete = c.CreateCommand();
            delete.Transaction = tx;
            delete.CommandText = "DELETE FROM scripts WHERE test_case_id=$id";
            delete.Parameters.AddWithValue("$id", id);
            delete.ExecuteNonQuery();
        }
        else
        {
            id = CreateCase(c, tx, input);
            using var key = c.CreateCommand();
            key.Transaction = tx;
            key.CommandText = "UPDATE test_cases SET sync_key=$key WHERE id=$id";
            key.Parameters.AddWithValue("$key", newCopy ? $"{syncKey}-copy-{id}" : syncKey);
            key.Parameters.AddWithValue("$id", id);
            key.ExecuteNonQuery();
        }
        foreach (var script in scripts)
            CreateScript(c, tx, script with { TestCaseId = id });
        tx.Commit();
        return id;
    }

    public bool DeleteCase(long id)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM test_cases WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public List<ScriptItem> QueryScripts(string? search = null, long? testCaseId = null)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT s.*, tc.title AS case_title FROM scripts s LEFT JOIN test_cases tc ON tc.id=s.test_case_id WHERE 1=1";
        if (!string.IsNullOrWhiteSpace(search)) { cmd.CommandText += " AND (s.name LIKE $q OR s.content LIKE $q)"; cmd.Parameters.AddWithValue("$q", $"%{search.Trim()}%"); }
        if (testCaseId.HasValue) { cmd.CommandText += " AND s.test_case_id=$cid"; cmd.Parameters.AddWithValue("$cid", testCaseId.Value); }
        cmd.CommandText += " ORDER BY s.id DESC";
        using var r = cmd.ExecuteReader(); var list = new List<ScriptItem>();
        while (r.Read()) list.Add(ReadScript(r));
        return list;
    }
    public ScriptItem? GetScript(long id) => QueryScripts().FirstOrDefault(s => s.Id == id);

    public long CreateScript(ScriptInput input)
    {
        using var c = Open();
        return CreateScript(c, null, input);
    }

    private long CreateScript(SqliteConnection c, SqliteTransaction? tx, ScriptInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new ArgumentException("腳本名稱不可空白");
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT INTO scripts(test_case_id,name,script_type,content,version_note,created_at,updated_at) VALUES($cid,$n,$t,$ct,$v,$now,$now); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$cid", (object?)input.TestCaseId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", input.Name.Trim());
        cmd.Parameters.AddWithValue("$t", input.ScriptType == "run-code" ? "run-code" : "cli");
        cmd.Parameters.AddWithValue("$ct", input.Content ?? ""); cmd.Parameters.AddWithValue("$v", input.VersionNote ?? "");
        cmd.Parameters.AddWithValue("$now", Now());
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public bool UpdateScript(long id, ScriptInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new ArgumentException("腳本名稱不可空白");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE scripts SET test_case_id=$cid,name=$n,script_type=$t,content=$ct,version_note=$v,updated_at=$now WHERE id=$id";
        cmd.Parameters.AddWithValue("$cid", (object?)input.TestCaseId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$n", input.Name.Trim());
        cmd.Parameters.AddWithValue("$t", input.ScriptType == "run-code" ? "run-code" : "cli");
        cmd.Parameters.AddWithValue("$ct", input.Content ?? ""); cmd.Parameters.AddWithValue("$v", input.VersionNote ?? "");
        cmd.Parameters.AddWithValue("$now", Now()); cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool DeleteScript(long id)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "DELETE FROM scripts WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    public List<RunItem> QueryRuns(int limit = 100)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM runs ORDER BY id DESC LIMIT $lim";
        cmd.Parameters.AddWithValue("$lim", limit);
        using var r = cmd.ExecuteReader(); var list = new List<RunItem>();
        while (r.Read()) list.Add(ReadRun(r));
        return list;
    }

    public RunItem? GetRun(long id)
    {
        var run = QueryRuns(10000).FirstOrDefault(r => r.Id == id);
        if (run == null) return null;
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM run_steps WHERE run_id=$id ORDER BY step_order";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader(); var steps = new List<RunStep>();
        while (r.Read()) steps.Add(new RunStep(L(r, "id"), L(r, "run_id"), Convert.ToInt32(r["step_order"]), S(r, "command"),
            r["exit_code"] is DBNull ? null : Convert.ToInt32(r["exit_code"]), S(r, "stdout"), S(r, "stderr"), L(r, "duration_ms"), S(r, "status")));
        return run with { Steps = steps };
    }

    public (long Cases, long Scripts, long Runs, long Pass, long Fail) DashboardCounts()
    {
        using var c = Open();
        long Count(string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar()); }
        return (Count("SELECT COUNT(*) FROM test_cases"), Count("SELECT COUNT(*) FROM scripts"),
            Count("SELECT COUNT(*) FROM runs"), Count("SELECT COUNT(*) FROM runs WHERE status='通過'"),
            Count("SELECT COUNT(*) FROM runs WHERE status='失敗'"));
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string ExportJson()
    {
        // 匯出不含密碼明文：帳號組只匯出 label/username，匯入後需重新填密碼
        var credentials = QuerySpaces().SelectMany(sp => QueryCredentials(sp.Id))
            .Select(cr => cr with { Password = "" }).ToList();
        return JsonSerializer.Serialize(new ExportData(Now(), QueryCases(), QueryScripts(), QuerySpaces(), credentials), JsonOpts);
    }

    public (int Cases, int Scripts) ImportJson(string json)
    {
        var input = JsonSerializer.Deserialize<ImportData>(json, JsonOpts)
            ?? throw new ArgumentException("匯入檔案格式不正確");
        var caseMap = new Dictionary<long, long>(); int importedCases = 0, importedScripts = 0;
        var spaceMap = new Dictionary<long, long>();
        var credentialMap = new Dictionary<long, long>();
        using var c = Open(); using var tx = c.BeginTransaction();
        foreach (var sp in input.Spaces ?? new())
        {
            if (string.IsNullOrWhiteSpace(sp.Name)) continue;
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO spaces(name,domain,description,created_at,updated_at) VALUES($n,$d,$desc,$now,$now); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$n", sp.Name); cmd.Parameters.AddWithValue("$d", sp.Domain ?? "");
            cmd.Parameters.AddWithValue("$desc", sp.Description ?? ""); cmd.Parameters.AddWithValue("$now", Now());
            spaceMap[sp.Id] = Convert.ToInt64(cmd.ExecuteScalar());
        }
        foreach (var cr in input.Credentials ?? new())
        {
            if (string.IsNullOrWhiteSpace(cr.Label) || !spaceMap.TryGetValue(cr.SpaceId, out var newSpaceId)) continue;
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO space_credentials(space_id,label,username,password_encrypted,created_at,updated_at) VALUES($sid,$l,$u,$pw,$now,$now); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$sid", newSpaceId); cmd.Parameters.AddWithValue("$l", cr.Label);
            cmd.Parameters.AddWithValue("$u", cr.Username ?? "");
            // 匯出檔預設不含密碼；若檔案中真的有密碼，匯入時加密儲存
            cmd.Parameters.AddWithValue("$pw", _protector.Protect(cr.Password ?? ""));
            cmd.Parameters.AddWithValue("$now", Now());
            credentialMap[cr.Id] = Convert.ToInt64(cmd.ExecuteScalar());
        }
        foreach (var tc in input.TestCases ?? new())
        {
            if (string.IsNullOrWhiteSpace(tc.Title)) continue;
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            long? newSpaceId = tc.SpaceId.HasValue && spaceMap.TryGetValue(tc.SpaceId.Value, out var nsid) ? nsid : null;
            long? newCredId = tc.CredentialId.HasValue && credentialMap.TryGetValue(tc.CredentialId.Value, out var ncid) ? ncid : null;
            if (!newSpaceId.HasValue) newCredId = null;
            cmd.CommandText = "INSERT INTO test_cases(title,description,priority,tags,status,created_at,updated_at,space_id,credential_id) VALUES($t,$d,$p,$tg,$s,$n,$n,$sid,$cid); SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$sid", (object?)newSpaceId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cid", (object?)newCredId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$t", tc.Title); cmd.Parameters.AddWithValue("$d", tc.Description ?? "");
            cmd.Parameters.AddWithValue("$p", string.IsNullOrWhiteSpace(tc.Priority) ? "中" : tc.Priority);
            cmd.Parameters.AddWithValue("$tg", tc.Tags ?? ""); cmd.Parameters.AddWithValue("$s", string.IsNullOrWhiteSpace(tc.Status) ? "啟用" : tc.Status);
            cmd.Parameters.AddWithValue("$n", Now());
            caseMap[tc.Id] = Convert.ToInt64(cmd.ExecuteScalar()); importedCases++;
        }
        foreach (var sc in input.Scripts ?? new())
        {
            if (string.IsNullOrWhiteSpace(sc.Name)) continue;
            long? newCaseId = sc.TestCaseId.HasValue && caseMap.TryGetValue(sc.TestCaseId.Value, out var nid) ? nid : null;
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO scripts(test_case_id,name,script_type,content,version_note,created_at,updated_at) VALUES($cid,$n,$t,$ct,$v,$now,$now)";
            cmd.Parameters.AddWithValue("$cid", (object?)newCaseId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$n", sc.Name); cmd.Parameters.AddWithValue("$t", sc.ScriptType == "run-code" ? "run-code" : "cli");
            cmd.Parameters.AddWithValue("$ct", sc.Content ?? ""); cmd.Parameters.AddWithValue("$v", sc.VersionNote ?? "");
            cmd.Parameters.AddWithValue("$now", Now());
            cmd.ExecuteNonQuery(); importedScripts++;
        }
        tx.Commit();
        return (importedCases, importedScripts);
    }

    // ---------- Spaces / 帳號組 ----------
    public List<SpaceItem> QuerySpaces()
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT sp.*, (SELECT COUNT(*) FROM space_credentials cr WHERE cr.space_id=sp.id) AS cred_count FROM spaces sp ORDER BY sp.id";
        using var r = cmd.ExecuteReader(); var list = new List<SpaceItem>();
        while (r.Read()) list.Add(new SpaceItem(L(r, "id"), S(r, "name"), S(r, "domain"), S(r, "description"),
            S(r, "created_at"), S(r, "updated_at"), Convert.ToInt32(r["cred_count"])));
        return list;
    }

    public SpaceItem? GetSpace(long id) => QuerySpaces().FirstOrDefault(s => s.Id == id);

    public long CreateSpace(SpaceInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new ArgumentException("Space 名稱不可空白");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO spaces(name,domain,description,created_at,updated_at) VALUES($n,$d,$desc,$now,$now); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$n", input.Name.Trim()); cmd.Parameters.AddWithValue("$d", (input.Domain ?? "").Trim());
        cmd.Parameters.AddWithValue("$desc", input.Description ?? ""); cmd.Parameters.AddWithValue("$now", Now());
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public bool UpdateSpace(long id, SpaceInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) throw new ArgumentException("Space 名稱不可空白");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE spaces SET name=$n,domain=$d,description=$desc,updated_at=$now WHERE id=$id";
        cmd.Parameters.AddWithValue("$n", input.Name.Trim()); cmd.Parameters.AddWithValue("$d", (input.Domain ?? "").Trim());
        cmd.Parameters.AddWithValue("$desc", input.Description ?? ""); cmd.Parameters.AddWithValue("$now", Now());
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>刪除 Space：帳號組連帶刪除；案例保留，改為未指定 Space。</summary>
    public bool DeleteSpace(long id)
    {
        using var c = Open(); using var tx = c.BeginTransaction();
        void Exec(string sql)
        {
            using var cmd = c.CreateCommand(); cmd.Transaction = tx;
            cmd.CommandText = sql; cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        Exec("UPDATE test_cases SET space_id=NULL, credential_id=NULL WHERE space_id=$id");
        Exec("DELETE FROM space_credentials WHERE space_id=$id");
        using var del = c.CreateCommand(); del.Transaction = tx;
        del.CommandText = "DELETE FROM spaces WHERE id=$id"; del.Parameters.AddWithValue("$id", id);
        var ok = del.ExecuteNonQuery() > 0;
        tx.Commit();
        return ok;
    }

    public List<SpaceCredential> QueryCredentials(long spaceId)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM space_credentials WHERE space_id=$sid ORDER BY id";
        cmd.Parameters.AddWithValue("$sid", spaceId);
        using var r = cmd.ExecuteReader(); var list = new List<SpaceCredential>();
        while (r.Read()) list.Add(new SpaceCredential(L(r, "id"), L(r, "space_id"), S(r, "label"), S(r, "username"),
            _protector.Unprotect(S(r, "password_encrypted")), S(r, "created_at"), S(r, "updated_at")));
        return list;
    }

    public SpaceCredential? GetCredential(long id)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM space_credentials WHERE id=$id";
        cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new SpaceCredential(L(r, "id"), L(r, "space_id"), S(r, "label"), S(r, "username"),
            _protector.Unprotect(S(r, "password_encrypted")), S(r, "created_at"), S(r, "updated_at"));
    }

    public long CreateCredential(SpaceCredentialInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Label)) throw new ArgumentException("帳號組名稱不可空白");
        if (GetSpace(input.SpaceId) is null) throw new ArgumentException("所選 Space 不存在，請重新選擇。");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO space_credentials(space_id,label,username,password_encrypted,created_at,updated_at) VALUES($sid,$l,$u,$pw,$now,$now); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$sid", input.SpaceId); cmd.Parameters.AddWithValue("$l", input.Label.Trim());
        cmd.Parameters.AddWithValue("$u", (input.Username ?? "").Trim());
        cmd.Parameters.AddWithValue("$pw", _protector.Protect(input.Password ?? ""));
        cmd.Parameters.AddWithValue("$now", Now());
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public bool UpdateCredential(long id, SpaceCredentialInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Label)) throw new ArgumentException("帳號組名稱不可空白");
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE space_credentials SET label=$l,username=$u,password_encrypted=$pw,updated_at=$now WHERE id=$id";
        cmd.Parameters.AddWithValue("$l", input.Label.Trim());
        cmd.Parameters.AddWithValue("$u", (input.Username ?? "").Trim());
        cmd.Parameters.AddWithValue("$pw", _protector.Protect(input.Password ?? ""));
        cmd.Parameters.AddWithValue("$now", Now()); cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>刪除帳號組：使用它的案例改為不使用帳號組。</summary>
    public bool DeleteCredential(long id)
    {
        using var c = Open(); using var tx = c.BeginTransaction();
        using (var upd = c.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = "UPDATE test_cases SET credential_id=NULL WHERE credential_id=$id";
            upd.Parameters.AddWithValue("$id", id);
            upd.ExecuteNonQuery();
        }
        using var del = c.CreateCommand(); del.Transaction = tx;
        del.CommandText = "DELETE FROM space_credentials WHERE id=$id"; del.Parameters.AddWithValue("$id", id);
        var ok = del.ExecuteNonQuery() > 0;
        tx.Commit();
        return ok;
    }

    // ---------- 批量測試 ----------
    public long CreateBatchRun(long? spaceId, string spaceName, string domain, int totalCases)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO batch_runs(space_id,space_name,domain,started_at,status,total_cases) VALUES($sid,$name,$d,$now,'執行中',$total); SELECT last_insert_rowid();";
        cmd.Parameters.AddWithValue("$sid", (object?)spaceId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$name", spaceName); cmd.Parameters.AddWithValue("$d", domain);
        cmd.Parameters.AddWithValue("$now", Now()); cmd.Parameters.AddWithValue("$total", totalCases);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    public void AddBatchItem(long batchRunId, long? testCaseId, string caseTitle, string credentialLabel,
        long? scriptId, string scriptName, long? runId, string result, long durationMs, string note = "")
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO batch_run_items(batch_run_id,test_case_id,case_title,credential_label,script_id,script_name,run_id,result,duration_ms,note) VALUES($b,$cid,$title,$cred,$sid,$sname,$rid,$result,$d,$note)";
        cmd.Parameters.AddWithValue("$b", batchRunId);
        cmd.Parameters.AddWithValue("$cid", (object?)testCaseId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$title", caseTitle); cmd.Parameters.AddWithValue("$cred", credentialLabel);
        cmd.Parameters.AddWithValue("$sid", (object?)scriptId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$sname", scriptName);
        cmd.Parameters.AddWithValue("$rid", (object?)runId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$result", result); cmd.Parameters.AddWithValue("$d", durationMs);
        cmd.Parameters.AddWithValue("$note", note);
        cmd.ExecuteNonQuery();
    }

    public void FinishBatchRun(long id, string status, int passed, int failed, int cancelled, long durationMs)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE batch_runs SET status=$s,finished_at=$f,passed_cases=$p,failed_cases=$fa,cancelled_cases=$ca,duration_ms=$d WHERE id=$id";
        cmd.Parameters.AddWithValue("$s", status); cmd.Parameters.AddWithValue("$f", Now());
        cmd.Parameters.AddWithValue("$p", passed); cmd.Parameters.AddWithValue("$fa", failed);
        cmd.Parameters.AddWithValue("$ca", cancelled); cmd.Parameters.AddWithValue("$d", durationMs);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static BatchRun ReadBatch(SqliteDataReader r) => new(L(r, "id"), LN(r, "space_id"), S(r, "space_name"), S(r, "domain"),
        S(r, "started_at"), r["finished_at"] is DBNull ? null : S(r, "finished_at"), S(r, "status"),
        Convert.ToInt32(r["total_cases"]), Convert.ToInt32(r["passed_cases"]), Convert.ToInt32(r["failed_cases"]),
        Convert.ToInt32(r["cancelled_cases"]), L(r, "duration_ms"));

    public BatchRun? GetBatchRun(long id)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM batch_runs WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadBatch(r) : null;
    }

    public BatchRun? LatestBatchRun(long? spaceId)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = spaceId.HasValue
            ? "SELECT * FROM batch_runs WHERE space_id=$sid ORDER BY id DESC LIMIT 1"
            : "SELECT * FROM batch_runs ORDER BY id DESC LIMIT 1";
        if (spaceId.HasValue) cmd.Parameters.AddWithValue("$sid", spaceId.Value);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadBatch(r) : null;
    }

    public List<BatchRunItem> QueryBatchItems(long batchRunId)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT * FROM batch_run_items WHERE batch_run_id=$id ORDER BY id";
        cmd.Parameters.AddWithValue("$id", batchRunId);
        using var r = cmd.ExecuteReader(); var list = new List<BatchRunItem>();
        while (r.Read()) list.Add(new BatchRunItem(L(r, "id"), L(r, "batch_run_id"), LN(r, "test_case_id"),
            S(r, "case_title"), S(r, "credential_label"), LN(r, "script_id"), S(r, "script_name"),
            LN(r, "run_id"), S(r, "result"), L(r, "duration_ms"), S(r, "note")));
        return list;
    }

    // ---------- 同步識別與一般設定 ----------
    public string GetSetting(string key, string def = "")
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT value FROM settings WHERE key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string ?? def;
    }
    public void SetSetting(string key, string value)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v";
        cmd.Parameters.AddWithValue("$k", key); cmd.Parameters.AddWithValue("$v", value ?? "");
        cmd.ExecuteNonQuery();
    }
    public string GetCaseSyncKey(long id)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT sync_key FROM test_cases WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string ?? "";
    }
    public void SetCaseSyncKey(long id, string key)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE test_cases SET sync_key=$k WHERE id=$id";
        cmd.Parameters.AddWithValue("$k", key); cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
    public string GetSpaceSyncKey(long id)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT sync_key FROM spaces WHERE id=$id"; cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string ?? "";
    }
    public void SetSpaceSyncKey(long id, string key)
    {
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "UPDATE spaces SET sync_key=$k WHERE id=$id";
        cmd.Parameters.AddWithValue("$k", key); cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }
    public TestCase? FindCaseBySyncKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT tc.*, (SELECT COUNT(*) FROM scripts s WHERE s.test_case_id=tc.id) AS script_count FROM test_cases tc WHERE tc.sync_key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        using var r = cmd.ExecuteReader();
        return r.Read() ? ReadCase(r) : null;
    }
    public SpaceItem? FindSpaceBySyncKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return null;
        using var c = Open(); using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT sp.*, (SELECT COUNT(*) FROM space_credentials cr WHERE cr.space_id=sp.id) AS cred_count FROM spaces sp WHERE sp.sync_key=$k";
        cmd.Parameters.AddWithValue("$k", key);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new SpaceItem(L(r, "id"), S(r, "name"), S(r, "domain"), S(r, "description"),
            S(r, "created_at"), S(r, "updated_at"), Convert.ToInt32(r["cred_count"]));
    }
}
