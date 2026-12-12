using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StageCase;

public enum ImportConflictStrategy { Overwrite, Skip, NewCopy }

public sealed record ImportSummary(int Added, int Updated, int Skipped, int Failed, List<string> Messages)
{
    public override string ToString() =>
        $"新增 {Added}、更新 {Updated}、略過 {Skipped}、失敗 {Failed}" +
        (Messages.Count > 0 ? "\n" + string.Join("\n", Messages) : "");
}

/// <summary>
/// Git 友善的案例檔案格式：
///   spaces/&lt;space-slug&gt;/space.json（帳號組只含 label/username，永遠不含密碼）
///   cases/&lt;case-slug&gt;/case.json
///   cases/&lt;case-slug&gt;/scripts/&lt;script&gt;.pwcli | .js
/// slug 在首次匯出時產生並存回 DB（sync_key），之後改標題不換路徑，避免 git 大量刪除/新增。
/// 中文標題 slug 為 case-&lt;id&gt;-&lt;雜湊&gt;，穩定且不衝突。
/// </summary>
public static class CaseFileSync
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public sealed record SpaceFile(string Key, string Name, string Domain, string Description,
        List<CredentialFile> Credentials);
    public sealed record CredentialFile(string Label, string Username);
    public sealed record CaseFile(string Key, string Title, string Description, string Priority, string Tags,
        string Status, string? SpaceKey, string? CredentialLabel, List<ScriptFile> Scripts);
    public sealed record ScriptFile(string Name, string Type, string File, string VersionNote);

    public static string Slugify(string text, string fallbackPrefix, long id)
    {
        var ascii = Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        if (ascii.Length >= 2)
            return $"{ascii}-{id}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..6].ToLowerInvariant();
        return $"{fallbackPrefix}-{id}-{hash}";
    }

    private static string EnsureSpaceKey(Db db, SpaceItem space, bool persist)
    {
        var key = db.GetSpaceSyncKey(space.Id);
        if (string.IsNullOrEmpty(key))
        {
            key = Slugify(space.Name, "space", space.Id);
            if (persist) db.SetSpaceSyncKey(space.Id, key);
        }
        ValidateSyncKey(key);
        return key;
    }

    private static string EnsureCaseKey(Db db, TestCase testCase, bool persist)
    {
        var key = db.GetCaseSyncKey(testCase.Id);
        if (string.IsNullOrEmpty(key))
        {
            key = Slugify(testCase.Title, "case", testCase.Id);
            if (persist) db.SetCaseSyncKey(testCase.Id, key);
        }
        ValidateSyncKey(key);
        return key;
    }

    /// <summary>匯出到資料夾。spaces/、cases/ 為受管理目錄，會重寫以反映刪除；其他檔案不動。</summary>
    public static ImportSummary ExportFolder(Db db, string root, bool persistKeys = true)
    {
        Directory.CreateDirectory(root);
        foreach (var managed in new[] { "spaces", "cases" })
        {
            var dir = Path.Combine(root, managed);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
        }
        int spaces = 0, cases = 0;
        var spaceKeys = new Dictionary<long, string>();
        foreach (var space in db.QuerySpaces())
        {
            var key = EnsureSpaceKey(db, space, persistKeys);
            spaceKeys[space.Id] = key;
            var dir = Path.Combine(root, "spaces", key);
            Directory.CreateDirectory(dir);
            var file = new SpaceFile(key, space.Name, space.Domain, space.Description,
                db.QueryCredentials(space.Id).Select(c => new CredentialFile(c.Label, c.Username)).ToList());
            File.WriteAllText(Path.Combine(dir, "space.json"), JsonSerializer.Serialize(file, JsonOpts));
            spaces++;
        }
        foreach (var testCase in db.QueryCases().OrderBy(c => c.Id))
        {
            var key = EnsureCaseKey(db, testCase, persistKeys);
            var dir = Path.Combine(root, "cases", key);
            var scriptsDir = Path.Combine(dir, "scripts");
            Directory.CreateDirectory(scriptsDir);
            var scriptFiles = new List<ScriptFile>();
            foreach (var script in db.QueryScripts(null, testCase.Id).OrderBy(s => s.Id))
            {
                var ext = script.ScriptType == "run-code" ? ".js" : ".pwcli";
                var fileName = Slugify(script.Name, "script", script.Id) + ext;
                File.WriteAllText(Path.Combine(scriptsDir, fileName), script.Content);
                scriptFiles.Add(new ScriptFile(script.Name, script.ScriptType, "scripts/" + fileName, script.VersionNote));
            }
            string? credentialLabel = null;
            if (testCase.CredentialId.HasValue)
                credentialLabel = db.GetCredential(testCase.CredentialId.Value)?.Label;
            var file = new CaseFile(key, testCase.Title, testCase.Description, testCase.Priority, testCase.Tags,
                testCase.Status,
                testCase.SpaceId.HasValue && spaceKeys.TryGetValue(testCase.SpaceId.Value, out var sk) ? sk : null,
                credentialLabel, scriptFiles);
            File.WriteAllText(Path.Combine(dir, "case.json"), JsonSerializer.Serialize(file, JsonOpts));
            cases++;
        }
        var readme = Path.Combine(root, "README.md");
        if (!File.Exists(readme)) File.WriteAllText(readme, RepoReadme);
        return new ImportSummary(cases, 0, 0, 0, new List<string> { $"已匯出 {spaces} 個 Space、{cases} 個案例到 {root}（不含任何密碼）" });
    }

    public static ImportSummary ImportFolder(Db db, string root, ImportConflictStrategy strategy)
    {
        int added = 0, updated = 0, skipped = 0, failed = 0;
        var messages = new List<string>();
        if (!Directory.Exists(root))
            return new ImportSummary(0, 0, 0, 1, new List<string> { $"資料夾不存在：{root}" });

        var enumeration = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        // Spaces 先匯入，案例才能對應
        var spaceMap = new Dictionary<string, long>();
        var spacesDir = Path.Combine(root, "spaces");
        if (Directory.Exists(spacesDir) && (File.GetAttributes(spacesDir) & FileAttributes.ReparsePoint) == 0)
        {
            foreach (var spaceJson in Directory.EnumerateFiles(spacesDir, "space.json", enumeration).OrderBy(x => x))
            {
                try
                {
                    var file = JsonSerializer.Deserialize<SpaceFile>(File.ReadAllText(spaceJson), JsonOpts)
                        ?? throw new InvalidDataException("space.json 格式不正確");
                    ValidateSyncKey(file.Key);
                    var existing = db.FindSpaceBySyncKey(file.Key)
                        ?? db.QuerySpaces().FirstOrDefault(s => s.Name == file.Name && s.Domain == file.Domain);
                    long spaceId;
                    if (existing is null)
                    {
                        spaceId = db.CreateSpace(new SpaceInput(file.Name, file.Domain, file.Description));
                        db.SetSpaceSyncKey(spaceId, file.Key);
                    }
                    else
                    {
                        spaceId = existing.Id;
                        if (strategy == ImportConflictStrategy.Overwrite)
                        {
                            db.UpdateSpace(spaceId, new SpaceInput(file.Name, file.Domain, file.Description));
                            db.SetSpaceSyncKey(spaceId, file.Key);
                        }
                    }
                    spaceMap[file.Key] = spaceId;
                    foreach (var cred in file.Credentials ?? new())
                    {
                        var existingCred = db.QueryCredentials(spaceId).FirstOrDefault(c => c.Label == cred.Label);
                        if (existingCred is null)
                            db.CreateCredential(new SpaceCredentialInput(spaceId, cred.Label, cred.Username, ""));
                        else if (strategy == ImportConflictStrategy.Overwrite)
                            // 匯入檔不含密碼：保留本機已填的密碼，只更新 username
                            db.UpdateCredential(existingCred.Id,
                                new SpaceCredentialInput(spaceId, cred.Label, cred.Username, existingCred.Password));
                    }
                }
                catch (Exception ex) { failed++; messages.Add($"Space 匯入失敗（{spaceJson}）：{ex.Message}"); }
            }
        }

        var casesDir = Path.Combine(root, "cases");
        if (Directory.Exists(casesDir) && (File.GetAttributes(casesDir) & FileAttributes.ReparsePoint) == 0)
        {
            foreach (var caseJson in Directory.EnumerateFiles(casesDir, "case.json", enumeration).OrderBy(x => x))
            {
                try
                {
                    var file = JsonSerializer.Deserialize<CaseFile>(File.ReadAllText(caseJson), JsonOpts)
                        ?? throw new InvalidDataException("case.json 格式不正確");
                    ValidateSyncKey(file.Key);
                    var caseDir = Path.GetDirectoryName(caseJson)!;
                    long? spaceId = file.SpaceKey is not null && spaceMap.TryGetValue(file.SpaceKey, out var sid) ? sid : null;
                    long? credentialId = null;
                    if (spaceId.HasValue && !string.IsNullOrEmpty(file.CredentialLabel))
                        credentialId = db.QueryCredentials(spaceId.Value)
                            .FirstOrDefault(c => c.Label == file.CredentialLabel)?.Id;
                    var input = new TestCaseInput(file.Title, file.Description, file.Priority, file.Tags, file.Status,
                        spaceId, credentialId);
                    var existing = db.FindCaseBySyncKey(file.Key);
                    if (existing is not null && strategy == ImportConflictStrategy.Skip)
                    {
                        skipped++;
                        continue;
                    }

                    // Read the whole case before touching its current database rows.
                    var scripts = ReadCaseScripts(caseDir, file.Scripts ?? new());
                    var newCopy = existing is not null && strategy == ImportConflictStrategy.NewCopy;
                    if (newCopy) input = input with { Title = file.Title + "（匯入副本）" };
                    db.SaveImportedCase(newCopy ? null : existing?.Id, input, file.Key, newCopy, scripts);
                    if (existing is null || newCopy) added++;
                    else updated++;
                }
                catch (Exception ex) { failed++; messages.Add($"案例匯入失敗（{caseJson}）：{ex.Message}"); }
            }
        }
        if (added + updated > 0)
            messages.Add("提醒：匯入的帳號組不含密碼，請到 Spaces 分頁各自填寫密碼。");
        return new ImportSummary(added, updated, skipped, failed, messages);
    }

    private static void ValidateSyncKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !Regex.IsMatch(key, @"^[a-z0-9][a-z0-9-]*-[a-z0-9]+$"))
            throw new InvalidDataException("同步識別碼格式不正確。");
    }

    private static List<ScriptInput> ReadCaseScripts(string caseDir, List<ScriptFile> entries)
    {
        var result = new List<ScriptInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.Name) || entry.Type is not ("cli" or "run-code")
                || string.IsNullOrWhiteSpace(entry.File))
                throw new InvalidDataException("腳本名稱、類型或檔案路徑不正確。");

            // Format v1 exports flat files directly under scripts/. Enforce that contract.
            var parts = entry.File.Replace('\\', '/').Split('/');
            var ext = entry.Type == "run-code" ? ".js" : ".pwcli";
            if (parts.Length != 2 || parts[0] != "scripts"
                || !Regex.IsMatch(parts[1], @"^[A-Za-z0-9_-][A-Za-z0-9_.-]*$")
                || !parts[1].EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                || !seen.Add(parts[1]))
                throw new InvalidDataException("腳本檔案必須位於 scripts/ 且不得重複。");

            var directory = Path.Combine(caseDir, "scripts");
            var path = Path.Combine(directory, parts[1]);
            if (!File.Exists(path))
                throw new FileNotFoundException($"缺少腳本檔案：scripts/{parts[1]}");
            foreach (var item in new[] { caseDir, directory, path })
                if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("不接受以符號連結匯入腳本。");

            var content = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(content))
                throw new InvalidDataException($"腳本不可空白：scripts/{parts[1]}");
            result.Add(new ScriptInput(null, entry.Name, entry.Type, content, entry.VersionNote));
        }
        return result;
    }

    internal static void PersistExportKeys(Db db, string root)
    {
        // Persist only the keys represented in the reviewed package, even if a title was edited meanwhile.
        foreach (var space in db.QuerySpaces())
        {
            var key = Slugify(space.Name, "space", space.Id);
            if (string.IsNullOrEmpty(db.GetSpaceSyncKey(space.Id)) && File.Exists(Path.Combine(root, "spaces", key, "space.json")))
                db.SetSpaceSyncKey(space.Id, key);
        }
        foreach (var item in db.QueryCases())
        {
            var key = Slugify(item.Title, "case", item.Id);
            if (string.IsNullOrEmpty(db.GetCaseSyncKey(item.Id)) && File.Exists(Path.Combine(root, "cases", key, "case.json")))
                db.SetCaseSyncKey(item.Id, key);
        }
    }

    public const string RepoReadme = """
        # StageCase 測試案例庫

        本 repo 由 StageCase 匯出，供不同測試人員分享測試案例。GitHub / GitLab / 自架 Git 皆可使用。

        ## 結構

        - `spaces/<space-slug>/space.json`：Space 名稱、公用 Domain、說明、帳號組（label / username）
        - `cases/<case-slug>/case.json`：案例標題、說明、優先級、標籤、狀態、所屬 Space 與帳號組 label
        - `cases/<case-slug>/scripts/*.pwcli`：playwright-cli 指令序列
        - `cases/<case-slug>/scripts/*.js`：JavaScript run-code 腳本

        ## 密碼

        匯出**永遠不含密碼明文**。匯入後請在 StageCase 的 Spaces 分頁，各自填寫帳號密碼；
        腳本以 `{{DOMAIN}}`、`{{USERNAME}}`、`{{PASSWORD}}` 變數帶入，不要把真實密碼寫進腳本或 commit 到 repo。
        """;
}
