using System.Diagnostics;
using System.Text;

namespace StageCase;

/// <summary>
/// 共用 git repository 同步：GitHub / GitLab（含自架）都只是標準 git remote，
/// 不寫死單一平台 API。認證交給 git credential manager / SSH key，
/// App 不儲存 token 或密碼，也不把帳密寫進 remote URL。
/// </summary>
public static class GitSync
{
    public sealed record GitResult(int ExitCode, string Stdout, string Stderr, string? Error)
    {
        public bool Success => Error is null && ExitCode == 0;
        public string Combined => (Stdout + "\n" + Stderr).Trim();
    }

    public sealed record GitStatus(bool IsRepo, string Branch, int Ahead, int Behind,
        List<string> ChangedFiles, List<string> ConflictFiles, string Detail);

    public static string DetectProvider(string url)
    {
        var u = (url ?? "").Trim().ToLowerInvariant();
        if (u.Length == 0) return "一般 Git";
        // 取 host：https://host/... 或 git@host:...
        string host;
        var schemeIdx = u.IndexOf("://", StringComparison.Ordinal);
        if (schemeIdx >= 0)
        {
            var rest = u[(schemeIdx + 3)..];
            var at = rest.LastIndexOf('@');
            if (at >= 0) rest = rest[(at + 1)..];
            host = rest.Split('/')[0].Split(':')[0];
        }
        else if (u.Contains('@') && u.Contains(':'))
        {
            host = u[(u.IndexOf('@') + 1)..].Split(':')[0];
        }
        else host = u.Split('/')[0];
        if (host == "github.com" || host.EndsWith(".github.com")) return "GitHub";
        if (host == "gitlab.com" || host.Contains("gitlab")) return "GitLab";
        return "一般 Git";
    }

    public static async Task<GitResult> RunGitAsync(string? workingDirectory, Action<string>? output,
        params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
            psi.WorkingDirectory = workingDirectory;
        foreach (var a in args) psi.ArgumentList.Add(a);
        // 不讓 git 卡在終端機帳密輸入；HTTPS 認證由 credential manager 處理、SSH 由 key 處理
        psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
        output?.Invoke("$ git " + string.Join(" ", args.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)));
        try
        {
            using var proc = Process.Start(psi);
            if (proc is null) return new GitResult(-1, "", "", "無法啟動 git 程序");
            var outTask = proc.StandardOutput.ReadToEndAsync();
            var errTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(180));
            try { await proc.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return new GitResult(-1, await Safe(outTask), await Safe(errTask), "git 指令逾時（180 秒）");
            }
            var stdout = await outTask; var stderr = await errTask;
            if (!string.IsNullOrWhiteSpace(stdout)) output?.Invoke(stdout.TrimEnd());
            if (!string.IsNullOrWhiteSpace(stderr)) output?.Invoke(stderr.TrimEnd());
            return new GitResult(proc.ExitCode, stdout, stderr, null);
        }
        catch (Exception ex)
        {
            return new GitResult(-1, "", "",
                $"無法執行 git：{ex.Message}。請先安裝 Git（https://git-scm.com/downloads）並確認 git --version 可用。");
        }
    }

    private static async Task<string> Safe(Task<string> t)
    {
        try { return await t.WaitAsync(TimeSpan.FromSeconds(2)); } catch { return ""; }
    }

    public static async Task<bool> IsGitAvailableAsync(Action<string>? output = null)
        => (await RunGitAsync(null, output, "--version")).Success;

    public static async Task<GitResult> CloneAsync(string url, string localPath, string branch, Action<string>? output)
    {
        if (Directory.Exists(Path.Combine(localPath, ".git")))
            return new GitResult(0, "本機已是 git repo，略過 clone。", "", null);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(localPath))!);
        var args = new List<string> { "clone" };
        if (!string.IsNullOrWhiteSpace(branch)) { args.Add("-b"); args.Add(branch.Trim()); }
        args.Add(url.Trim()); args.Add(localPath);
        var result = await RunGitAsync(null, output, args.ToArray());
        if (!result.Success && !string.IsNullOrWhiteSpace(branch))
        {
            // 空 repo 尚無該分支：改用一般 clone，再建立本機分支，首次 Push 會建立遠端分支
            if (Directory.Exists(localPath)) Directory.Delete(localPath, recursive: true);
            result = await RunGitAsync(null, output, "clone", url.Trim(), localPath);
            if (result.Success)
            {
                var checkout = await RunGitAsync(localPath, output, "checkout", "-B", branch.Trim());
                if (!checkout.Success) return checkout;
            }
        }
        return result;
    }

    public static async Task<GitStatus> StatusAsync(string localPath, Action<string>? output, bool fetch = true)
    {
        if (!Directory.Exists(Path.Combine(localPath, ".git")))
            return new GitStatus(false, "", 0, 0, new(), new(), "本機路徑還不是 git repo，請先 Clone。");
        if (fetch) await RunGitAsync(localPath, output, "fetch", "--prune");
        var branch = (await RunGitAsync(localPath, null, "branch", "--show-current")).Stdout.Trim();
        var status = await RunGitAsync(localPath, null, "status", "--porcelain");
        var changed = new List<string>();
        var conflicts = new List<string>();
        foreach (var line in status.Stdout.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.Length < 4) continue;
            var code = line[..2];
            var file = line[3..].Trim();
            changed.Add(file);
            if (code.Contains('U') || code is "AA" or "DD") conflicts.Add(file);
        }
        int ahead = 0, behind = 0;
        var counts = await RunGitAsync(localPath, null, "rev-list", "--left-right", "--count", "HEAD...@{upstream}");
        if (counts.Success)
        {
            var parts = counts.Stdout.Trim().Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2) { int.TryParse(parts[0], out ahead); int.TryParse(parts[1], out behind); }
        }
        var detail = $"分支 {branch} · 領先遠端 {ahead} 個 commit · 落後遠端 {behind} 個 commit · 本機變更 {changed.Count} 個檔案" +
                     (conflicts.Count > 0 ? $" · 衝突 {conflicts.Count} 個檔案" : "");
        output?.Invoke(detail);
        return new GitStatus(true, branch, ahead, behind, changed, conflicts, detail);
    }

    /// <summary>Pull（--ff-only）後由呼叫端匯入。衝突/分歧時停止並回報，不自動亂解。</summary>
    public static async Task<GitResult> PullAsync(string localPath, string branch, Action<string>? output)
    {
        var status = await StatusAsync(localPath, output);
        if (!status.IsRepo) return new GitResult(-1, "", "", status.Detail);
        if (status.ConflictFiles.Count > 0)
            return new GitResult(-1, "", "",
                $"偵測到 merge conflict 檔案：{string.Join(", ", status.ConflictFiles)}。請在本機 repo 手動解決衝突、commit 後再 Pull/Push；StageCase 不會自動處理衝突。");
        if (status.ChangedFiles.Count > 0)
            return new GitResult(-1, "", "",
                $"本機 repo 有未 commit 的變更（{string.Join(", ", status.ChangedFiles.Take(10))}），請先 Push 或手動處理後再 Pull，避免覆蓋。");
        var result = await RunGitAsync(localPath, output, "pull", "--ff-only", "origin",
            string.IsNullOrWhiteSpace(branch) ? status.Branch : branch.Trim());
        if (!result.Success)
            return result with
            {
                Error = "Pull 失敗（可能本機與遠端已分歧）。請在本機 repo 執行 git pull 手動處理衝突後再同步；StageCase 不會 force 或自動解衝突。\n" + result.Combined
            };
        return result;
    }

    /// <summary>先在暫存目錄產生清單，確認後才更動工作樹；不 force push。</summary>
    public static async Task<GitResult> PushAsync(Db db, string localPath, string branch,
        string commitTemplate, Func<List<string>, Task<bool>> confirmChanges, Action<string>? output)
    {
        static GitResult Reject(string message) => new(-1, "", "", message);

        var preview = Directory.CreateTempSubdirectory("stagecase-sync-").FullName;
        try
        {
            var status = await StatusAsync(localPath, output, fetch: false);
            if (!status.IsRepo) return Reject(status.Detail);
            var target = string.IsNullOrWhiteSpace(branch) ? status.Branch : branch.Trim();
            if (string.IsNullOrEmpty(target) || target != status.Branch)
                return Reject("目前 checkout 的分支與設定不同，請先切換至同步分支。");

            var clean = await CheckSyncTreeAsync(localPath);
            if (!clean.Success) return clean;
            var fetch = await RunGitAsync(localPath, output, "fetch", "--prune", "origin");
            if (!fetch.Success) return fetch;
            var head = await RunGitAsync(localPath, null, "rev-parse", "--verify", "HEAD");
            var remote = await RunGitAsync(localPath, output, "ls-remote", "--heads", "origin", $"refs/heads/{target}");
            if (!remote.Success) return remote;
            var remoteHead = remote.Stdout.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (remoteHead is not null && (!head.Success || remoteHead != head.Stdout.Trim()))
                return Reject("本機與遠端分支版本不同。請先確認本機 commit 與遠端變更再同步。");

            var summary = CaseFileSync.ExportFolder(db, preview, persistKeys: false);
            var paths = SnapshotManagedFiles(localPath);
            var candidate = SnapshotManagedFiles(preview);
            var union = paths.Keys.Union(candidate.Keys, StringComparer.Ordinal).ToList();
            if (union.Count != union.Distinct(StringComparer.OrdinalIgnoreCase).Count())
                return Reject("現有與預覽路徑的大小寫不一致，請先修正同步庫。");
            var files = union
                .Where(path => path != "README.md" || !paths.ContainsKey(path)) // 保留既有 README
                .Where(path => !paths.TryGetValue(path, out var old) || !candidate.TryGetValue(path, out var next) || old != next)
                .OrderBy(path => path, StringComparer.Ordinal).ToList();
            if (files.Count == 0) return new GitResult(0, "沒有需要同步的案例變更。", "", null);

            if (!await confirmChanges(files.ToList()))
                return Reject("使用者取消 Push，未更動工作樹或暫存區。");

            clean = await CheckSyncTreeAsync(localPath);
            if (!clean.Success) return clean;
            var currentHead = await RunGitAsync(localPath, null, "rev-parse", "--verify", "HEAD");
            var currentBranch = await RunGitAsync(localPath, null, "branch", "--show-current");
            var current = SnapshotManagedFiles(localPath);
            if (!currentBranch.Success || currentBranch.Stdout.Trim() != target || head.Success != currentHead.Success
                || head.Stdout != currentHead.Stdout || !paths.OrderBy(x => x.Key).SequenceEqual(current.OrderBy(x => x.Key)))
                return Reject("本機內容在預覽後已變更，請重新預覽。");

            foreach (var path in files)
            {
                var destination = Path.Combine(localPath, path);
                if (!candidate.ContainsKey(path)) File.Delete(destination);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Copy(Path.Combine(preview, path), destination, overwrite: true);
                }
            }
            output?.Invoke(summary.ToString());

            var add = await RunGitAsync(localPath, output, ["--literal-pathspecs", "add", "-A", "--", .. files]);
            if (!add.Success) return add;
            var message = (string.IsNullOrWhiteSpace(commitTemplate)
                    ? "chore: update StageCase test cases {date}" : commitTemplate)
                .Replace("{date}", DateTime.Now.ToString("yyyy-MM-dd HH:mm"));
            var commit = await RunGitAsync(localPath, output,
                ["--literal-pathspecs", "commit", "--only", "-m", message, "--", .. files]);
            if (!commit.Success) return commit;

            CaseFileSync.PersistExportKeys(db, preview);
            return await RunGitAsync(localPath, output, "push", "origin", $"HEAD:refs/heads/{target}");
        }
        catch (Exception ex)
        {
            return Reject($"同步失敗：{ex.Message}");
        }
        finally
        {
            try { Directory.Delete(preview, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task<GitResult> CheckSyncTreeAsync(string path)
    {
        var status = await RunGitAsync(path, null, "status", "--porcelain", "--untracked-files=all");
        if (!status.Success) return status;
        if (!string.IsNullOrWhiteSpace(status.Stdout))
            return new(-1, "", "", "本機同步庫有未提交的變更，請先處理；未更動工作樹或暫存區。");
        var ignored = await RunGitAsync(path, null, "ls-files", "--others", "--ignored", "--exclude-standard",
            "--", "spaces", "cases", "README.md");
        if (!ignored.Success) return ignored;
        return string.IsNullOrWhiteSpace(ignored.Stdout) ? status
            : new(-1, "", "", "同步目錄有 Git 忽略的本機檔案，請先移出。");
    }

    private static Dictionary<string, string> SnapshotManagedFiles(string root)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string path)
        {
            var attrs = File.GetAttributes(path);
            if ((attrs & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("同步目錄不得包含符號連結。");
            if ((attrs & FileAttributes.Directory) != 0)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path)) Visit(child);
                return;
            }
            var relative = Path.GetRelativePath(root, path);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            var knownFile = relative == "README.md" || parts is ["spaces", _, "space.json"]
                || parts is ["cases", _, "case.json"]
                || (parts is ["cases", _, "scripts", _] && Path.GetExtension(relative) is ".pwcli" or ".js");
            if (!knownFile)
                throw new InvalidDataException($"同步目錄包含未受管理的檔案：{relative}");
            if (!unique.Add(relative)) throw new InvalidDataException("同步目錄包含大小寫衝突的檔案路徑。");
            using var file = File.OpenRead(path);
            files.Add(relative, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)));
        }
        foreach (var name in new[] { "spaces", "cases", "README.md" })
        {
            var path = Path.Combine(root, name);
            if (Path.Exists(path))
            {
                if ((name == "README.md" && Directory.Exists(path)) || (name != "README.md" && !Directory.Exists(path)))
                    throw new InvalidDataException($"同步路徑類型不正確：{name}");
                Visit(path);
            }
        }
        return files;
    }
}
