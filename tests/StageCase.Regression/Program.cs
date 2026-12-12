using StageCase;

if (!OperatingSystem.IsLinux())
    throw new PlatformNotSupportedException("Run this regression suite on Linux; it uses a shell fixture for playwright-cli.");

var root = Directory.CreateTempSubdirectory("stagecase-regression-").FullName;
try
{
    await RunOutcomes();
    ImportIsAtomic();
    CaseGroupsPreserveCases();
    await PushDoesNotTouchUnapprovedFiles();
    Console.WriteLine("All StageCase regression checks passed.");
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, recursive: true);
}

Db Database(string name) => new(Path.Combine(root, name, "stagecase.db"));

async Task RunOutcomes()
{
    var db = Database("runner");
    var cli = Path.Combine(root, "playwright-fixture");
    File.WriteAllText(cli, """
        #!/bin/sh
        if [ "$1" = "--raw" ] && [ "$2" = "eval" ]; then
          printf '"%s"\n' "$STAGECASE_FIXTURE_URL"
        fi
        """.Replace("\r\n", "\n") + "\n");
    File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    db.SaveSettings(new AppSettings(cli, "https://example.test", root, 5,
        "STAGECASE_FIXTURE_URL=https://example.test/login"));
    var runner = new Runner(db);
    var spaceId = db.CreateSpace(new SpaceInput("Fixture", "https://example.test", ""));
    var cid = db.CreateCase(new TestCaseInput("Login fixture", "", "中", "", "啟用", spaceId));
    var scriptId = db.CreateScript(new ScriptInput(cid, "Login steps", "cli", "click login", ""));
    var script = db.GetScript(scriptId)!;
    Check((await runner.RunScriptAsync(script)).Status == "待確認", "Action-only script did not pass.");
    var batch = await new BatchRunner(db).RunAsync(db.GetSpace(spaceId)!,
        db.QueryCases().Where(c => c.Id == cid).ToList(), null, default);
    Check(batch.PassedCases == 0 && batch.PendingCases == 1 && batch.FailedCases == 0,
        "Batch keeps unverified cases out of the passing count.");
    var falseLogin = await runner.RunScriptAsync(script with { Content = "click login\nassert-url https://example.test/home" });
    Check(falseLogin.Status == "失敗" && falseLogin.Steps?.Last().ExitCode == 0,
        "Click exit code does not hide a URL mismatch.");
    var verified = script with { Content = "click login\nassert-url https://example.test/login" };
    Check((await runner.RunScriptAsync(verified)).Status == "通過", "Matching assertion passes.");
    var trial = await runner.RunScriptAsync(verified with { Id = 0, Name = "試跑" });
    var storedTrial = db.GetRun(trial.Id);
    Check(trial.Status == "通過" && trial.ScriptId is null && storedTrial?.ScriptId is null &&
        storedTrial?.TestCaseId == cid && db.QueryScripts(null, cid).Count == 1 &&
        db.GetScript(scriptId)?.Content == script.Content,
        "Draft trial is recorded against the case without saving or updating a script.");
    var incomplete = verified with { Content = verified.Content + "\n# [未轉換] expect(...)" };
    Check((await runner.RunScriptAsync(incomplete)).Status == "待確認", "Unconverted assertions are not silently cleared.");
}

void ImportIsAtomic()
{
    var db = Database("import");
    var cid = db.CreateCase(new TestCaseInput("Original title", "", "中", "", "啟用"));
    var first = db.CreateScript(new ScriptInput(cid, "First", "cli", "open https://example.test", ""));
    var second = db.CreateScript(new ScriptInput(cid, "Second", "cli", "snapshot", ""));
    var export = Path.Combine(root, "export");
    CaseFileSync.ExportFolder(db, export);
    var caseDir = Path.Combine(export, "cases", db.GetCaseSyncKey(cid)!);
    File.Delete(Directory.EnumerateFiles(Path.Combine(caseDir, "scripts")).First());
    var manifest = Path.Combine(caseDir, "case.json");
    File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("Original title", "Should not be written"));
    var summary = CaseFileSync.ImportFolder(db, export, ImportConflictStrategy.Overwrite);
    Check(summary.Failed == 1 && db.QueryCases().Single(c => c.Id == cid).Title == "Original title"
        && db.GetScript(first)?.Content == "open https://example.test" && db.GetScript(second)?.Content == "snapshot",
        "A missing file preserves the existing case and both scripts.");

    // Simulate a late database write failure after the original scripts would have been deleted.
    CaseFileSync.ExportFolder(db, export);
    using (var connection = db.Open())
    using (var command = connection.CreateCommand())
    {
        command.CommandText = """
            CREATE TRIGGER fail_regression_import BEFORE INSERT ON scripts
            WHEN NEW.name = 'Second'
            BEGIN SELECT RAISE(ABORT, 'fixture insert failure'); END;
            """;
        command.ExecuteNonQuery();
    }
    File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("Original title", "Rolled back title"));
    summary = CaseFileSync.ImportFolder(db, export, ImportConflictStrategy.Overwrite);
    Check(summary.Failed == 1 && db.QueryCases().Single(c => c.Id == cid).Title == "Original title"
        && db.GetScript(first) is not null && db.GetScript(second) is not null,
        "A database failure rolls back the entire case.");
}

void CaseGroupsPreserveCases()
{
    var original = Database("groups");
    var caseId = original.CreateCase(new TestCaseInput("Existing case", "", "中", "", "啟用"));
    var scriptId = original.CreateScript(new ScriptInput(caseId, "Existing steps", "cli", "snapshot", ""));
    // Reopen an older schema with cases already present but no grouping tables.
    using (var connection = original.Open())
    using (var command = connection.CreateCommand())
    {
        command.CommandText = "DROP TABLE case_group_memberships; DROP TABLE case_groups;";
        command.ExecuteNonQuery();
    }
    var db = new Db(original.DbPath);
    Check(db.QueryCaseGroups().Count == 0 && !db.QueryCaseGroupsByCase().ContainsKey(caseId)
        && db.GetScript(scriptId) is not null, "Legacy databases open with existing cases ungrouped.");
    var smoke = db.SaveCaseGroup(" Smoke ");
    var reports = db.SaveCaseGroup("Reporting");
    db.SetCaseGroup(caseId, smoke);
    db.SetCaseGroup(caseId, reports);
    var duplicateRejected = false;
    try { db.SaveCaseGroup("SMOKE"); }
    catch (ArgumentException) { duplicateRejected = true; }
    db.SaveCaseGroup("Reporting acceptance", reports);
    var reopened = new Db(original.DbPath);
    Check(duplicateRejected && reopened.QueryCaseGroupsByCase()[caseId] == reports
        && reopened.QueryCaseGroups().Single(g => g.Id == reports).Name == "Reporting acceptance"
        && reopened.QueryCaseGroups().Single(g => g.Id == reports).CaseCount == 1
        && reopened.QueryCaseGroups().Single(g => g.Id == smoke).CaseCount == 0,
        "Moving a case changes exactly one membership, survives reopening, and keeps counts correct.");
    Check(db.DeleteCaseGroup(reports) && !db.QueryCaseGroupsByCase().ContainsKey(caseId)
        && db.QueryCases().Any(c => c.Id == caseId) && db.GetScript(scriptId)?.TestCaseId == caseId,
        "Removing a group ungroups its cases but preserves their scripts.");
}

async Task PushDoesNotTouchUnapprovedFiles()
{
    var db = Database("git-db");
    var remote = Path.Combine(root, "remote.git");
    var local = Path.Combine(root, "local");
    await Git(null, "init", "--bare", "-b", "main", remote);
    await Git(null, "clone", remote, local);
    await Git(local, "config", "user.name", "StageCase Fixture");
    await Git(local, "config", "user.email", "fixture@example.test");
    File.WriteAllText(Path.Combine(local, "README.md"), "Original documentation");
    await Git(local, "add", "README.md");
    await Git(local, "commit", "-m", "Baseline");
    await Git(local, "push", "-u", "origin", "main");
    var before = await Git(local, "rev-parse", "HEAD");

    File.WriteAllText(Path.Combine(local, "unrelated.txt"), "existing staged work");
    await Git(local, "add", "unrelated.txt");
    var confirmed = false;
    var blocked = await GitSync.PushAsync(db, local, "main", "Sync", _ => Task.FromResult(confirmed = true), null);
    Check(!blocked.Success && !confirmed && (await Git(local, "diff", "--cached", "--name-only")).Trim() == "unrelated.txt",
        "Dirty working tree is blocked and existing staged work survives.");
    await Git(local, "reset", "--", "unrelated.txt");
    File.Delete(Path.Combine(local, "unrelated.txt"));

    var caseId = db.QueryCases().First().Id;
    var cancelled = await GitSync.PushAsync(db, local, "main", "Sync", files =>
    {
        Check(files.Count > 0 && !files.Contains("README.md"), "Preview is scoped to managed case files.");
        return Task.FromResult(false);
    }, null);
    Check(!cancelled.Success && string.IsNullOrEmpty(await Git(local, "status", "--porcelain"))
        && !Directory.Exists(Path.Combine(local, "cases")) && !Directory.Exists(Path.Combine(local, "spaces"))
        && string.IsNullOrEmpty(db.GetCaseSyncKey(caseId)) && await Git(local, "rev-parse", "HEAD") == before,
        "Cancellation leaves worktree, index, HEAD and case sync key unchanged.");

    var pushed = await GitSync.PushAsync(db, local, "main", "Sync", _ => Task.FromResult(true), null);
    Check(pushed.Success && Directory.Exists(Path.Combine(local, "cases"))
        && !string.IsNullOrEmpty(db.GetCaseSyncKey(caseId))
        && File.ReadAllText(Path.Combine(local, "README.md")) == "Original documentation"
        && await Git(local, "rev-parse", "HEAD") == await Git(remote, "rev-parse", "HEAD"),
        "Approved sync pushes case files without overwriting the existing README.");
}

static async Task<string> Git(string? path, params string[] args)
{
    var result = await GitSync.RunGitAsync(path, null, args);
    if (!result.Success) throw new Exception(result.Error ?? result.Combined);
    return result.Stdout;
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS: " + message);
}
