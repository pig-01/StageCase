using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StageCase.Gui;

/// <summary>
/// StageCase 命令列介面：同一支執行檔以 space/case/script/skill 等子命令
/// 啟動時，直接操作本機 SQLite（與 GUI 共用同一資料庫），供 agent
/// （claude/codex/gemini 等）或 shell 腳本建置測試案例與撰寫腳本。
///
/// 約定：--json 輸出乾淨 JSON（camelCase）到 stdout；錯誤寫 stderr，
/// exit code 0 成功、1 找不到、2 用法錯誤。絕不輸出密碼明文：
/// 帳號組只顯示 label/username（QueryCredentials 的 Password 欄位一律排除）。
/// </summary>
public static class StageCaseCli
{
    private static readonly HashSet<string> CliCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "--help", "-h", "help", "agent", "space", "case", "script", "skill",
    };

    /// <summary>
    /// 是否為 CLI 命令。注意 --self-test / --screenshot / --data-dir / --stub
    /// 是 GUI 參數，不是 CLI，不可攔截。
    /// </summary>
    public static bool IsCliCommand(string[] args) =>
        args.Length > 0 && CliCommands.Contains(args[0]);

    public static int Run(string[] args)
    {
        AttachParentConsoleOnWindows();
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
        }
        catch
        {
            // 無主控台時設定編碼可能失敗，忽略即可。
        }

        try
        {
            return Dispatch(args);
        }
        catch (HelpShownException)
        {
            return 0;
        }
        catch (CliException ex)
        {
            Console.Error.WriteLine($"錯誤：{ex.Message}");
            return ex.ExitCode;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"錯誤：{ex.Message}");
            return 2;
        }
        catch (FileNotFoundException ex)
        {
            Console.Error.WriteLine($"錯誤：找不到檔案：{ex.FileName ?? ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"錯誤：{ex.Message}");
            return 1;
        }
    }

    // Windows WinExe 沒有自己的主控台；從 cmd/PowerShell 啟動時需附加到
    // 父程序主控台並重開 stdout/stderr，否則輸出會消失。失敗不崩潰。
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    private static void AttachParentConsoleOnWindows()
    {
        if (!OperatingSystem.IsWindows())
            return;
        try
        {
            const int AttachParentProcess = -1;
            if (!AttachConsole(AttachParentProcess))
                return; // 已有主控台或無父主控台，維持原狀。
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), Encoding.UTF8)
            {
                AutoFlush = true,
            });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), Encoding.UTF8)
            {
                AutoFlush = true,
            });
        }
        catch
        {
            // 附加失敗不影響後續執行（例如輸出被重導向到檔案時）。
        }
    }

    // ------------------------------------------------------------------ 分派

    private static int Dispatch(string[] args)
    {
        // 允許全域選項寫在子命令之前（StageCase --db x case list），
        // 併入後續解析；IsCliCommand 仍只認子命令開頭。
        var leading = new List<string>();
        var i = 0;
        while (i < args.Length && IsGlobalOption(args[i]))
        {
            leading.Add(args[i]);
            if (!args[i].Contains('=') && i + 1 < args.Length)
                leading.Add(args[++i]);
            i++;
        }
        var rest = args.Skip(i).ToArray();
        if (rest.Length == 0)
            throw Usage("缺少子命令。執行 StageCase --help 查看用法。");

        var command = rest[0].ToLowerInvariant();
        var tail = leading.Concat(rest.Skip(1)).ToArray();

        switch (command)
        {
            case "--help":
            case "-h":
            case "help":
                Console.WriteLine(HelpText);
                return 0;
            case "agent":
                if (tail.Length == 0 || IsHelpToken(tail[0]))
                {
                    Console.WriteLine(HelpText);
                    return 0;
                }
                throw Usage($"未知的 agent 子命令「{tail[0]}」。agent 啟動請在 GUI 的 Agent 面板操作；CLI 用法見 StageCase --help。");
            case "space":
                return SpaceCommand(tail);
            case "case":
                return CaseCommand(tail);
            case "script":
                return ScriptCommand(tail);
            case "skill":
                return SkillCommand(tail);
            default:
                throw Usage($"未知命令「{rest[0]}」。執行 StageCase --help 查看用法。");
        }
    }

    private static bool IsGlobalOption(string arg) =>
        arg is "--db" or "--data-dir" ||
        arg.StartsWith("--db=", StringComparison.Ordinal) ||
        arg.StartsWith("--data-dir=", StringComparison.Ordinal);

    private static bool IsHelpToken(string arg) =>
        arg is "--help" or "-h" or "help";

    // ------------------------------------------------------------------ Space

    private static int SpaceCommand(string[] args)
    {
        var (sub, opt) = ParseSubcommand(args, "space");
        var db = OpenDb(opt);
        switch (sub)
        {
            case "list":
            {
                var spaces = db.QuerySpaces().Select(s => ToDto(db, s)).ToList();
                if (opt.Json) PrintJson(spaces);
                else if (spaces.Count == 0) Console.WriteLine("（尚無 Space，可用 space add 建立）");
                else foreach (var s in spaces) PrintSpace(s);
                return 0;
            }
            case "add":
            {
                var name = opt.Require("name", "space add --name <名稱> --domain <網域>");
                var domain = opt.Require("domain", "space add --name <名稱> --domain <網域>");
                var id = db.CreateSpace(new SpaceInput(name, domain, opt.Get("description") ?? ""));
                var created = ToDto(db, db.GetSpace(id)!);
                if (opt.Json) PrintJson(created);
                else { Console.WriteLine($"已建立 Space #{id}"); PrintSpace(created); }
                return 0;
            }
            case "update":
            {
                var id = opt.RequireId("space update <id> [--name] [--domain] [--description]");
                var existing = db.GetSpace(id) ?? throw NotFound($"找不到 Space #{id}。");
                if (!opt.HasAny("name", "domain", "description"))
                    throw Usage("space update 至少要提供 --name、--domain 或 --description 其中一項。");
                db.UpdateSpace(id, new SpaceInput(
                    opt.Get("name") ?? existing.Name,
                    opt.Get("domain") ?? existing.Domain,
                    opt.Get("description") ?? existing.Description));
                var updated = ToDto(db, db.GetSpace(id)!);
                if (opt.Json) PrintJson(updated);
                else { Console.WriteLine($"已更新 Space #{id}"); PrintSpace(updated); }
                return 0;
            }
            case "delete":
            {
                var id = opt.RequireId("space delete <id>");
                if (db.GetSpace(id) is null)
                    throw NotFound($"找不到 Space #{id}。");
                db.DeleteSpace(id);
                if (opt.Json) PrintJson(new DeletedDto(true, id));
                else Console.WriteLine($"已刪除 Space #{id}（帳號組連帶刪除，案例保留並改為未指定 Space）。");
                return 0;
            }
            default:
                throw Usage($"未知的 space 子命令「{sub}」，可用：list / add / update / delete。");
        }
    }

    // ------------------------------------------------------------------ Case

    private static int CaseCommand(string[] args)
    {
        var (sub, opt) = ParseSubcommand(args, "case");
        var db = OpenDb(opt);
        switch (sub)
        {
            case "list":
            {
                long? spaceId = null;
                if (opt.Get("space") is { } spaceRef)
                    spaceId = ResolveSpace(db, spaceRef).Id;
                var priority = opt.Get("priority");
                if (priority is not null) ValidatePriority(priority);
                var status = opt.Get("status");
                if (status is not null) ValidateStatus(status);
                var cases = db.QueryCases(opt.Get("search"), status, priority)
                    .Where(c => spaceId is null || c.SpaceId == spaceId)
                    .Select(c => ToDto(db, c, includeScripts: false))
                    .ToList();
                if (opt.Json) PrintJson(cases);
                else if (cases.Count == 0) Console.WriteLine("（沒有符合條件的案例）");
                else foreach (var c in cases) PrintCase(c, detailed: false);
                return 0;
            }
            case "show":
            {
                var id = opt.RequireId("case show <id>");
                var found = FindCase(db, id) ?? throw NotFound($"找不到案例 #{id}。");
                var dto = ToDto(db, found, includeScripts: true);
                if (opt.Json) PrintJson(dto);
                else PrintCase(dto, detailed: true);
                return 0;
            }
            case "add":
            {
                var title = opt.Require("title", "case add --title <標題> [--space <名稱或id>] [--credential <label或id>]");
                var (spaceId, credentialId) = ResolveCaseSpace(db, opt, existing: null);
                var priority = opt.Get("priority") ?? "中";
                ValidatePriority(priority);
                var status = opt.Get("status") ?? "啟用";
                ValidateStatus(status);
                var id = db.CreateCase(new TestCaseInput(
                    title, opt.Get("description") ?? "", priority,
                    opt.Get("tags") ?? "", status, spaceId, credentialId));
                var dto = ToDto(db, FindCase(db, id)!, includeScripts: true);
                if (opt.Json) PrintJson(dto);
                else { Console.WriteLine($"已建立案例 #{id}"); PrintCase(dto, detailed: true); }
                return 0;
            }
            case "update":
            {
                var id = opt.RequireId("case update <id> [欄位]");
                var existing = FindCase(db, id) ?? throw NotFound($"找不到案例 #{id}。");
                var (spaceId, credentialId) = ResolveCaseSpace(db, opt, existing);
                var priority = opt.Get("priority") ?? existing.Priority;
                ValidatePriority(priority);
                var status = opt.Get("status") ?? existing.Status;
                ValidateStatus(status);
                db.UpdateCase(id, new TestCaseInput(
                    opt.Get("title") ?? existing.Title,
                    opt.Get("description") ?? existing.Description,
                    priority,
                    opt.Get("tags") ?? existing.Tags,
                    status, spaceId, credentialId));
                var dto = ToDto(db, FindCase(db, id)!, includeScripts: true);
                if (opt.Json) PrintJson(dto);
                else { Console.WriteLine($"已更新案例 #{id}"); PrintCase(dto, detailed: true); }
                return 0;
            }
            case "delete":
            {
                var id = opt.RequireId("case delete <id>");
                if (FindCase(db, id) is null)
                    throw NotFound($"找不到案例 #{id}。");
                db.DeleteCase(id);
                if (opt.Json) PrintJson(new DeletedDto(true, id));
                else Console.WriteLine($"已刪除案例 #{id}（其腳本保留，改為未關聯案例）。");
                return 0;
            }
            default:
                throw Usage($"未知的 case 子命令「{sub}」，可用：list / show / add / update / delete。");
        }
    }

    /// <summary>
    /// 解析案例的 Space/帳號組。add 時 existing 為 null；
    /// update 時未提供的欄位保留原值，--no-space/--no-credential 清除。
    /// 只給 --credential 未給 --space 時，帳號組在所有 Space 中唯一才自動推定。
    /// </summary>
    private static (long? SpaceId, long? CredentialId) ResolveCaseSpace(
        Db db, Options opt, TestCase? existing)
    {
        if (opt.Flag("no-space"))
            return (null, null);

        long? spaceId = existing?.SpaceId;
        var spaceChanged = false;
        if (opt.Get("space") is { } spaceRef)
        {
            spaceId = ResolveSpace(db, spaceRef).Id;
            spaceChanged = existing is not null && existing.SpaceId != spaceId;
        }

        if (opt.Flag("no-credential"))
            return (spaceId, null);

        if (opt.Get("credential") is { } credRef)
        {
            if (spaceId is not null)
            {
                var cred = ResolveCredential(db, spaceId.Value, credRef);
                return (spaceId, cred.Id);
            }
            // 未指定 Space：在所有 Space 中找唯一符合的帳號組。
            var matches = db.QuerySpaces()
                .SelectMany(s => db.QueryCredentials(s.Id)
                    .Where(c => CredentialMatches(c, credRef))
                    .Select(c => (Space: s, Cred: c)))
                .ToList();
            if (matches.Count == 0)
                throw NotFound($"找不到帳號組「{credRef}」，請用 space list --json 確認 label 或 id。");
            if (matches.Count > 1)
                throw Usage($"帳號組「{credRef}」在多個 Space 中重複，請同時提供 --space 指定。");
            return (matches[0].Space.Id, matches[0].Cred.Id);
        }

        // 未提供帳號組：保留原值，但換了 Space 時舊帳號組不屬於新 Space 則清除。
        long? credentialId = existing?.CredentialId;
        if (spaceChanged && credentialId is not null && spaceId is not null &&
            db.QueryCredentials(spaceId.Value).All(c => c.Id != credentialId.Value))
        {
            credentialId = null;
        }
        return (spaceId, credentialId);
    }

    // ------------------------------------------------------------------ Script

    private static int ScriptCommand(string[] args)
    {
        var (sub, opt) = ParseSubcommand(args, "script");
        var db = OpenDb(opt);
        switch (sub)
        {
            case "list":
            {
                var caseId = opt.RequireLong("case", "script list --case <案例id>");
                if (FindCase(db, caseId) is null)
                    throw NotFound($"找不到案例 #{caseId}。");
                var scripts = db.QueryScripts(null, caseId).Select(ToDto).ToList();
                if (opt.Json) PrintJson(scripts);
                else if (scripts.Count == 0) Console.WriteLine($"（案例 #{caseId} 尚無腳本）");
                else foreach (var s in scripts) PrintScript(s, detailed: false);
                return 0;
            }
            case "show":
            {
                var id = opt.RequireId("script show <id>");
                var found = db.GetScript(id) ?? throw NotFound($"找不到腳本 #{id}。");
                var dto = ToDto(found);
                if (opt.Json) PrintJson(dto);
                else PrintScript(dto, detailed: true);
                return 0;
            }
            case "add":
            {
                var caseId = opt.RequireLong("case", "script add --case <案例id> --name <名稱> (--content | --file)");
                if (FindCase(db, caseId) is null)
                    throw NotFound($"找不到案例 #{caseId}。");
                var name = opt.Require("name", "script add --case <案例id> --name <名稱> (--content | --file)");
                var type = opt.Get("type") ?? "cli";
                ValidateScriptType(type);
                var content = ReadContent(opt, required: true)!;
                var id = db.CreateScript(new ScriptInput(
                    caseId, name, type, content, opt.Get("version-note") ?? ""));
                var dto = ToDto(db.GetScript(id)!);
                if (opt.Json) PrintJson(dto);
                else { Console.WriteLine($"已建立腳本 #{id}"); PrintScript(dto, detailed: false); }
                return 0;
            }
            case "update":
            {
                var id = opt.RequireId("script update <id> [欄位]");
                var existing = db.GetScript(id) ?? throw NotFound($"找不到腳本 #{id}。");
                var type = opt.Get("type") ?? existing.ScriptType;
                ValidateScriptType(type);
                long? caseId = existing.TestCaseId;
                if (opt.Get("case") is not null)
                {
                    caseId = opt.RequireLong("case", "script update <id> --case <案例id>");
                    if (FindCase(db, caseId.Value) is null)
                        throw NotFound($"找不到案例 #{caseId}。");
                }
                db.UpdateScript(id, new ScriptInput(
                    caseId,
                    opt.Get("name") ?? existing.Name,
                    type,
                    ReadContent(opt, required: false) ?? existing.Content,
                    opt.Get("version-note") ?? existing.VersionNote));
                var dto = ToDto(db.GetScript(id)!);
                if (opt.Json) PrintJson(dto);
                else { Console.WriteLine($"已更新腳本 #{id}"); PrintScript(dto, detailed: false); }
                return 0;
            }
            case "delete":
            {
                var id = opt.RequireId("script delete <id>");
                if (db.GetScript(id) is null)
                    throw NotFound($"找不到腳本 #{id}。");
                db.DeleteScript(id);
                if (opt.Json) PrintJson(new DeletedDto(true, id));
                else Console.WriteLine($"已刪除腳本 #{id}。");
                return 0;
            }
            default:
                throw Usage($"未知的 script 子命令「{sub}」，可用：list / show / add / update / delete。");
        }
    }

    private static string? ReadContent(Options opt, bool required)
    {
        var content = opt.Get("content");
        var file = opt.Get("file");
        if (content is not null && file is not null)
            throw Usage("--content 與 --file 只能擇一。");
        if (file is not null)
        {
            if (!File.Exists(file))
                throw NotFound($"找不到腳本檔案「{file}」。");
            return File.ReadAllText(file, Encoding.UTF8);
        }
        if (content is null && required)
            throw Usage("缺少腳本內容，請提供 --content \"<內容>\" 或 --file <路徑>。");
        return content;
    }

    // ------------------------------------------------------------------ Skill

    private static int SkillCommand(string[] args)
    {
        var (sub, opt) = ParseSubcommand(args, "skill");
        switch (sub)
        {
            case "path":
            {
                var path = Path.Combine(DefaultSkillDirectory(), "SKILL.md");
                if (opt.Json) PrintJson(new SkillPathDto(path, File.Exists(path)));
                else Console.WriteLine(path);
                return 0;
            }
            case "install":
            {
                var target = opt.Get("target") ?? DefaultSkillDirectory();
                var path = AgentLauncher.InstallSkill(target);
                if (opt.Json) PrintJson(new SkillPathDto(path, true));
                else Console.WriteLine($"已安裝 SKILL.md：{path}");
                return 0;
            }
            case "show":
                Console.WriteLine(AgentLauncher.SkillText);
                return 0;
            default:
                throw Usage($"未知的 skill 子命令「{sub}」，可用：path / install / show。");
        }
    }

    /// <summary>預設 skill 安裝目錄：目前工作目錄下的 .agents/skills/stagecase。</summary>
    private static string DefaultSkillDirectory() =>
        Path.Combine(Directory.GetCurrentDirectory(), ".agents", "skills", "stagecase");

    // ------------------------------------------------------------------ 資料庫

    /// <summary>
    /// 決定資料庫路徑，優先序：--db &gt; --data-dir &gt; 環境變數 STAGECASE_DB
    /// &gt; Db.ResolveDefaultPath()（含 PTM_DATA_DIR 與 exe 同目錄 data/）。
    /// </summary>
    private static Db OpenDb(Options opt)
    {
        string path;
        if (opt.Get("db") is { } dbPath)
            path = Path.GetFullPath(dbPath);
        else if (opt.Get("data-dir") is { } dataDir)
            path = Path.Combine(Path.GetFullPath(dataDir), "stagecase.db");
        else if (Environment.GetEnvironmentVariable("STAGECASE_DB") is { Length: > 0 } envDb)
            path = Path.GetFullPath(envDb);
        else
            path = Db.ResolveDefaultPath();
        return new Db(path);
    }

    private static TestCase? FindCase(Db db, long id) =>
        db.QueryCases().FirstOrDefault(c => c.Id == id);

    private static SpaceItem ResolveSpace(Db db, string reference)
    {
        var spaces = db.QuerySpaces();
        if (long.TryParse(reference, out var id))
        {
            var byId = spaces.FirstOrDefault(s => s.Id == id);
            if (byId is not null) return byId;
        }
        var byName = spaces
            .Where(s => string.Equals(s.Name, reference, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (byName.Count == 1) return byName[0];
        if (byName.Count > 1)
            throw Usage($"有多個 Space 名稱為「{reference}」，請改用 id 指定（space list --json 可查）。");
        throw NotFound($"找不到 Space「{reference}」，請用 space list --json 確認名稱或 id。");
    }

    private static bool CredentialMatches(SpaceCredential cred, string reference) =>
        (long.TryParse(reference, out var id) && cred.Id == id) ||
        string.Equals(cred.Label, reference, StringComparison.OrdinalIgnoreCase);

    private static SpaceCredential ResolveCredential(Db db, long spaceId, string reference)
    {
        var matches = db.QueryCredentials(spaceId)
            .Where(c => CredentialMatches(c, reference))
            .ToList();
        if (matches.Count == 1) return matches[0];
        if (matches.Count > 1)
            throw Usage($"此 Space 中有多組帳號 label 為「{reference}」，請改用 id 指定（space list --json 可查）。");
        throw NotFound($"此 Space 中找不到帳號組「{reference}」，請用 space list --json 確認 label 或 id。");
    }

    // ------------------------------------------------------------------ 驗證

    private static void ValidatePriority(string priority)
    {
        if (priority is not ("高" or "中" or "低"))
            throw Usage($"--priority 只能是 高 / 中 / 低，收到「{priority}」。");
    }

    private static void ValidateStatus(string status)
    {
        if (status is not ("啟用" or "停用"))
            throw Usage($"--status 只能是 啟用 / 停用，收到「{status}」。");
    }

    private static void ValidateScriptType(string type)
    {
        if (type is not ("cli" or "run-code"))
            throw Usage($"--type 只能是 cli / run-code，收到「{type}」。");
    }

    // ------------------------------------------------------------------ DTO（絕不含密碼）

    private sealed record CredentialDto(long Id, string Label, string Username);

    private sealed record SpaceDto(
        long Id, string Name, string Domain, string Description,
        string CreatedAt, string UpdatedAt, List<CredentialDto> Credentials);

    private sealed record ScriptDto(
        long Id, long? TestCaseId, string? TestCaseTitle, string Name, string ScriptType,
        string Content, string VersionNote, string CreatedAt, string UpdatedAt);

    private sealed record CaseDto(
        long Id, string Title, string Description, string Priority, string Tags, string Status,
        long? SpaceId, string? SpaceName, long? CredentialId, string? CredentialLabel,
        string? CredentialUsername, int ScriptCount, string CreatedAt, string UpdatedAt,
        List<ScriptDto>? Scripts);

    private sealed record DeletedDto(bool Deleted, long Id);

    private sealed record SkillPathDto(string Path, bool Exists);

    private static SpaceDto ToDto(Db db, SpaceItem space) => new(
        space.Id, space.Name, space.Domain, space.Description,
        space.CreatedAt, space.UpdatedAt,
        // 只取 label/username，Password 明文欄位刻意不帶入 DTO。
        db.QueryCredentials(space.Id)
            .Select(c => new CredentialDto(c.Id, c.Label, c.Username))
            .ToList());

    private static ScriptDto ToDto(ScriptItem script) => new(
        script.Id, script.TestCaseId, script.TestCaseTitle, script.Name, script.ScriptType,
        script.Content, script.VersionNote, script.CreatedAt, script.UpdatedAt);

    private static CaseDto ToDto(Db db, TestCase testCase, bool includeScripts)
    {
        string? spaceName = null, credLabel = null, credUsername = null;
        if (testCase.SpaceId is { } spaceId)
        {
            spaceName = db.GetSpace(spaceId)?.Name;
            if (testCase.CredentialId is { } credId)
            {
                var cred = db.QueryCredentials(spaceId).FirstOrDefault(c => c.Id == credId);
                credLabel = cred?.Label;
                credUsername = cred?.Username;
            }
        }
        return new CaseDto(
            testCase.Id, testCase.Title, testCase.Description, testCase.Priority,
            testCase.Tags, testCase.Status, testCase.SpaceId, spaceName,
            testCase.CredentialId, credLabel, credUsername, testCase.ScriptCount,
            testCase.CreatedAt, testCase.UpdatedAt,
            includeScripts
                ? db.QueryScripts(null, testCase.Id).Select(ToDto).ToList()
                : null);
    }

    // ------------------------------------------------------------------ 輸出

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static void PrintJson<T>(T value) =>
        Console.WriteLine(JsonSerializer.Serialize(value, JsonOptions));

    private static void PrintSpace(SpaceDto s)
    {
        Console.WriteLine($"#{s.Id} {s.Name} | {s.Domain}" +
            (s.Description.Length > 0 ? $" | {s.Description}" : ""));
        foreach (var c in s.Credentials)
            Console.WriteLine($"    帳號組 #{c.Id} {c.Label} | {c.Username}");
    }

    private static void PrintCase(CaseDto c, bool detailed)
    {
        Console.WriteLine($"#{c.Id} {c.Title} | 優先級 {c.Priority} | {c.Status} | 腳本 {c.ScriptCount} 支" +
            (c.SpaceName is not null ? $" | Space {c.SpaceName}" : "") +
            (c.CredentialLabel is not null ? $" | 帳號組 {c.CredentialLabel}" : "") +
            (c.Tags.Length > 0 ? $" | 標籤 {c.Tags}" : ""));
        if (!detailed) return;
        if (c.Description.Length > 0)
            Console.WriteLine($"    說明：{c.Description}");
        Console.WriteLine($"    建立 {c.CreatedAt} | 更新 {c.UpdatedAt}");
        if (c.Scripts is { Count: > 0 })
        {
            Console.WriteLine("    腳本清單：");
            foreach (var s in c.Scripts)
                Console.WriteLine($"      #{s.Id} {s.Name} | {s.ScriptType}" +
                    (s.VersionNote.Length > 0 ? $" | {s.VersionNote}" : ""));
        }
        else
        {
            Console.WriteLine("    腳本清單：（無）");
        }
    }

    private static void PrintScript(ScriptDto s, bool detailed)
    {
        Console.WriteLine($"#{s.Id} {s.Name} | {s.ScriptType}" +
            (s.TestCaseId is not null ? $" | 案例 #{s.TestCaseId}" : "") +
            (s.VersionNote.Length > 0 ? $" | {s.VersionNote}" : ""));
        if (!detailed) return;
        Console.WriteLine("    ---- 腳本內容 ----");
        foreach (var line in s.Content.Replace("\r\n", "\n").Split('\n'))
            Console.WriteLine($"    {line}");
        Console.WriteLine("    ------------------");
    }

    // ------------------------------------------------------------------ 參數解析

    private sealed class HelpShownException : Exception { }

    private sealed class CliException(string message, int exitCode) : Exception(message)
    {
        public int ExitCode { get; } = exitCode;
    }

    private static CliException Usage(string message) => new(message, 2);
    private static CliException NotFound(string message) => new(message, 1);

    private static (string Subcommand, Options Options) ParseSubcommand(string[] args, string command)
    {
        if (args.Length == 0 || IsHelpToken(args[0]))
        {
            Console.WriteLine(HelpText);
            throw new HelpShownException();
        }
        var sub = args[0].ToLowerInvariant();
        var options = Options.Parse(args.Skip(1).ToArray());
        if (options.Flag("help"))
        {
            Console.WriteLine(HelpText);
            throw new HelpShownException();
        }
        return (sub, options);
    }

    /// <summary>簡易選項解析：--key value / --key=value / --flag，位置參數另存。</summary>
    private sealed class Options
    {
        private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
        {
            "db", "data-dir", "name", "domain", "description", "title", "space",
            "credential", "priority", "tags", "status", "search", "case", "type",
            "content", "file", "version-note", "target",
        };

        private static readonly HashSet<string> FlagOptions = new(StringComparer.OrdinalIgnoreCase)
        {
            "json", "help", "no-space", "no-credential",
        };

        private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
        {
            ["desc"] = "description",
        };

        private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _positional = new();

        public bool Json => _flags.Contains("json");
        public bool Flag(string name) => _flags.Contains(name);
        public string? Get(string name) =>
            _values.TryGetValue(name, out var value) ? value : null;
        public bool HasAny(params string[] names) => names.Any(n => _values.ContainsKey(n));

        public string Require(string name, string usage)
        {
            var value = Get(name);
            if (string.IsNullOrWhiteSpace(value))
                throw Usage($"缺少必填選項 --{name}。用法：StageCase {usage}");
            return value;
        }

        public long RequireLong(string name, string usage)
        {
            var value = Require(name, usage);
            if (!long.TryParse(value, out var number))
                throw Usage($"--{name} 必須是數字 id，收到「{value}」。用法：StageCase {usage}");
            return number;
        }

        public long RequireId(string usage)
        {
            if (_positional.Count == 0)
                throw Usage($"缺少 id。用法：StageCase {usage}");
            if (_positional.Count > 1)
                throw Usage($"參數過多：{string.Join(" ", _positional)}。用法：StageCase {usage}");
            if (!long.TryParse(_positional[0], out var id))
                throw Usage($"id 必須是數字，收到「{_positional[0]}」。用法：StageCase {usage}");
            return id;
        }

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (arg is "--help" or "-h")
                {
                    options._flags.Add("help");
                    continue;
                }
                if (!arg.StartsWith("--", StringComparison.Ordinal))
                {
                    options._positional.Add(arg);
                    continue;
                }

                var body = arg[2..];
                string key;
                string? inlineValue = null;
                var eq = body.IndexOf('=');
                if (eq >= 0)
                {
                    key = body[..eq];
                    inlineValue = body[(eq + 1)..];
                }
                else
                {
                    key = body;
                }
                if (Aliases.TryGetValue(key, out var canonical))
                    key = canonical;

                if (FlagOptions.Contains(key))
                {
                    if (inlineValue is not null)
                        throw Usage($"--{key} 不接受值。");
                    options._flags.Add(key);
                }
                else if (ValueOptions.Contains(key))
                {
                    if (inlineValue is not null)
                    {
                        options._values[key] = inlineValue;
                    }
                    else if (i + 1 < args.Length)
                    {
                        // 值即使以 -- 開頭也照單全收（例如 --content 內容）。
                        options._values[key] = args[++i];
                    }
                    else
                    {
                        throw Usage($"選項 --{key} 缺少值。");
                    }
                }
                else
                {
                    throw Usage($"未知選項 --{key}。執行 StageCase --help 查看用法。");
                }
            }
            return options;
        }
    }

    // ------------------------------------------------------------------ 說明

    private const string HelpText = """
        StageCase CLI — 以命令列管理 playwright-cli 測試案例（與 GUI 共用本機 SQLite）

        用法：
          StageCase <space|case|script|skill> <子命令> [選項] [--json]
          StageCase --help            顯示本說明（agent --help 相同）
          StageCase                   不帶子命令時開啟 GUI

        Space（公用 Domain + 多組帳號密碼；CLI 只顯示 label/username，絕不輸出密碼）：
          StageCase space list [--json]
          StageCase space add --name <名稱> --domain <網域> [--description <說明>] [--json]
          StageCase space update <id> [--name <名稱>] [--domain <網域>] [--description <說明>] [--json]
          StageCase space delete <id> [--json]

        測試案例：
          StageCase case list [--space <名稱或id>] [--search <文字>] [--status 啟用|停用] [--priority 高|中|低] [--json]
          StageCase case show <id> [--json]                 含腳本清單
          StageCase case add --title <標題> [--description <說明>] [--space <名稱或id>]
                             [--credential <label或id>] [--priority 高|中|低] [--tags <標籤>]
                             [--status 啟用|停用] [--json]
          StageCase case update <id> [同 case add 欄位] [--no-space] [--no-credential] [--json]
          StageCase case delete <id> [--json]

        腳本（每行一條 playwright-cli 指令；或 --type run-code 的 JavaScript）：
          StageCase script list --case <案例id> [--json]
          StageCase script show <id> [--json]               含腳本內容
          StageCase script add --case <案例id> --name <名稱> [--type cli|run-code]
                               (--content "<內容>" | --file <路徑>) [--version-note <備註>] [--json]
          StageCase script update <id> [--name <名稱>] [--type cli|run-code]
                                  [--content "<內容>" | --file <路徑>] [--version-note <備註>] [--json]
          StageCase script delete <id> [--json]

        Agent Skill：
          StageCase skill path [--json]                     顯示預設安裝路徑（不寫檔）
          StageCase skill install [--target <目錄>] [--json]  安裝 SKILL.md 到目錄
          StageCase skill show                              印出內嵌 SKILL.md 全文

        全域選項（放在子命令之後）：
          --json                  輸出乾淨 JSON（camelCase）供程式/agent 解析
          --db <path>             指定 SQLite 檔案路徑
          --data-dir <dir>        指定資料目錄（資料庫為 <dir>/stagecase.db）
          環境變數 STAGECASE_DB   指定 SQLite 檔案路徑（優先序低於 --db / --data-dir）

        變數規則：腳本中以 {{DOMAIN}} / {{USERNAME}} / {{PASSWORD}} 使用 Space 的
        網域與帳號組帳密，執行時才替換；禁止把明文密碼寫進腳本或案例說明。

        Exit code：0 成功、1 找不到資料/檔案、2 用法錯誤。錯誤訊息寫在 stderr。

        範例：
          StageCase space list --json
          StageCase case add --title "登入流程" --space "正式站" --credential "管理員" --priority 高 --json
          StageCase script add --case 3 --name "登入流程" --type cli --file login.txt --json
          StageCase case show 3 --json
        """;
}
