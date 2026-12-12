using System.Diagnostics;

namespace StageCase;

/// <summary>依案例所選 Space/帳號組組出執行變數；未選 Space 時 fallback 全域 Base URL。</summary>
public static class CaseVariables
{
    public static Dictionary<string, string> Build(Db db, TestCase testCase,
        string? sessionPassword = null, string? sessionSecret = null)
    {
        var settings = db.GetSettings();
        var variables = new Dictionary<string, string>();
        var domain = settings.BaseUrl ?? "";
        if (testCase.SpaceId.HasValue && db.GetSpace(testCase.SpaceId.Value) is { } space
            && !string.IsNullOrWhiteSpace(space.Domain))
            domain = space.Domain.Trim();
        if (!string.IsNullOrEmpty(domain))
        {
            variables["DOMAIN"] = domain;
            variables["BASE_URL"] = domain;
        }
        if (testCase.CredentialId.HasValue && db.GetCredential(testCase.CredentialId.Value) is { } cred)
        {
            if (!string.IsNullOrEmpty(cred.Username)) variables["USERNAME"] = cred.Username;
            if (!string.IsNullOrEmpty(cred.Password)) variables["PASSWORD"] = cred.Password;
        }
        if (!string.IsNullOrEmpty(sessionPassword)) variables["PASSWORD"] = sessionPassword;
        if (!string.IsNullOrEmpty(sessionSecret)) variables["SECRET"] = sessionSecret;
        return variables;
    }

    public static string CredentialLabel(Db db, TestCase testCase)
    {
        if (!testCase.CredentialId.HasValue) return "";
        var cred = db.GetCredential(testCase.CredentialId.Value);
        return cred is null ? "" : $"{cred.Label}（{cred.Username}）";
    }
}

/// <summary>
/// Space 批量測試：依序執行每個案例的全部腳本（任一腳本失敗，該案例記失敗，
/// 但仍繼續跑下一個案例；同一案例後續腳本在失敗後略過）。
/// 取消後已完成結果保留，未執行案例標記為已取消。
/// </summary>
public sealed class BatchRunner
{
    private readonly Db _db;
    private readonly Runner _runner;
    public BatchRunner(Db db) { _db = db; _runner = new Runner(db); }

    public async Task<BatchRun> RunAsync(SpaceItem space, IReadOnlyList<TestCase> cases,
        Action<BatchProgress>? progress, CancellationToken cancellationToken,
        string? sessionPassword = null, string? sessionSecret = null)
    {
        var sw = Stopwatch.StartNew();
        var batchId = _db.CreateBatchRun(space.Id, space.Name, space.Domain, cases.Count);
        int passed = 0, failed = 0, cancelled = 0, pending = 0;

        for (int i = 0; i < cases.Count; i++)
        {
            var testCase = cases[i];
            var credentialLabel = CaseVariables.CredentialLabel(_db, testCase);
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled++;
                _db.AddBatchItem(batchId, testCase.Id, testCase.Title, credentialLabel, null, "", null, "已取消", 0, "批量測試已取消，未執行");
                progress?.Invoke(new BatchProgress(i + 1, cases.Count, testCase.Title, passed, failed, cancelled, "已取消", pending));
                continue;
            }

            progress?.Invoke(new BatchProgress(i + 1, cases.Count, testCase.Title, passed, failed, cancelled, "執行中", pending));
            var scripts = _db.QueryScripts(null, testCase.Id).OrderBy(s => s.Id).ToList();
            if (scripts.Count == 0)
            {
                failed++;
                _db.AddBatchItem(batchId, testCase.Id, testCase.Title, credentialLabel, null, "", null, "失敗", 0, "案例沒有腳本");
                progress?.Invoke(new BatchProgress(i + 1, cases.Count, testCase.Title, passed, failed, cancelled, "失敗（無腳本）", pending));
                continue;
            }

            var variables = CaseVariables.Build(_db, testCase, sessionPassword, sessionSecret);
            var caseOk = true;
            var caseCancelled = false;
            var casePending = false;
            foreach (var script in scripts)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    caseCancelled = true;
                    _db.AddBatchItem(batchId, testCase.Id, testCase.Title, credentialLabel, script.Id, script.Name, null, "已取消", 0, "批量測試已取消，未執行");
                    break;
                }
                if (!caseOk)
                {
                    _db.AddBatchItem(batchId, testCase.Id, testCase.Title, credentialLabel, script.Id, script.Name, null, "未執行", 0, "前一支腳本失敗，略過");
                    continue;
                }
                var run = await _runner.RunScriptAsync(script, variables, null, cancellationToken);
                _db.AddBatchItem(batchId, testCase.Id, testCase.Title, credentialLabel, script.Id, script.Name,
                    run.Id, run.Status, run.DurationMs, run.Status == "通過" ? "" : FirstLine(run.Error));
                if (run.Status == "已取消") caseCancelled = true;
                else if (run.Status == "待確認") casePending = true;
                else if (run.Status != "通過") caseOk = false;
            }

            if (caseCancelled) cancelled++;
            else if (!caseOk) failed++;
            else if (casePending) pending++;
            else passed++;
            progress?.Invoke(new BatchProgress(i + 1, cases.Count, testCase.Title, passed, failed, cancelled,
                caseCancelled ? "已取消" : !caseOk ? "失敗" : casePending ? "待確認" : "通過", pending));
        }

        sw.Stop();
        var status = cancellationToken.IsCancellationRequested ? "已取消" : "完成";
        _db.FinishBatchRun(batchId, status, passed, failed, cancelled, sw.ElapsedMilliseconds);
        return _db.GetBatchRun(batchId)!;
    }

    private static string FirstLine(string s) => (s ?? "").Split('\n')[0].Trim();
}
