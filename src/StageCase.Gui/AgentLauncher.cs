using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace StageCase.Gui;

/// <summary>
/// Agent 整合：內嵌 SKILL.md、組裝 prompt、並在終端機中啟動外部 agent
/// （claude / codex / gemini / 自訂指令），讓 agent 透過 StageCase CLI
/// 建置測試案例與撰寫 playwright-cli 腳本。
///
/// 安全設計：使用者 prompt 一律寫入暫存檔，傳給 agent 的只有固定短句
/// 「請閱讀 &lt;promptFile&gt; 並依指示執行」（或 {prompt_file} 佔位符替換後的
/// 檔案路徑），prompt 原文永遠不拼進 shell 字串，避免指令注入。
/// 所有參數都以 ProcessStartInfo.ArgumentList 陣列傳遞，不經 shell 解析；
/// Linux 終端機需要 shell 字串時，參數一律經 QuoteArgument 單引號跳脫。
/// </summary>
public static class AgentLauncher
{
    private const string SkillResourceName = "StageCase.Gui.Skill.SKILL.md";

    /// <summary>prompt 檔案路徑佔位符：自訂 agent 指令可寫成例如 <c>my-agent --file {prompt_file}</c>。</summary>
    public const string PromptFilePlaceholder = "{prompt_file}";

    private static readonly Lazy<string> _skillText = new(LoadSkillText);

    // BuildPlan 產生的 plan 只帶終端機 FileName；Launch 需要知道真正的 agent
    // 執行檔以檢查 PATH，故以 prompt 檔案路徑為鍵記錄。plan 若非 BuildPlan
    // 產生，Launch 退而檢查 plan.FileName 本身。
    private static readonly Dictionary<string, string> _planAgents = new();
    private static readonly object _planAgentsLock = new();

    /// <summary>內嵌的 SKILL.md 全文；資源缺失時回傳內建簡短版（確保不為空）。</summary>
    public static string SkillText => _skillText.Value;

    private static string LoadSkillText()
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            using var stream = asm.GetManifestResourceStream(SkillResourceName);
            if (stream is not null)
            {
                using var reader = new StreamReader(stream, Encoding.UTF8);
                var text = reader.ReadToEnd();
                if (!string.IsNullOrWhiteSpace(text))
                    return text;
            }
        }
        catch
        {
            // 資源讀取失敗時退回內建簡短版，不讓 GUI/CLI 因此崩潰。
        }
        return FallbackSkillText;
    }

    private const string FallbackSkillText = """
        ---
        name: stagecase
        description: 使用 StageCase CLI 管理測試案例與 playwright-cli 腳本（Space、案例、腳本 CRUD，支援 --json）。
        ---

        # StageCase Skill（簡短版）

        StageCase 執行檔同時是 GUI 與 CLI。用 CLI 操作本機 SQLite 資料庫：

        ```bash
        StageCase space list --json
        StageCase case list --json
        StageCase case add --title "登入測試" --space "正式站" --credential "管理員" --priority 高 --json
        StageCase script add --case 1 --name "登入流程" --type cli --file login.txt --json
        StageCase case show 1 --json
        ```

        腳本格式：每行一條 playwright-cli 指令（open / fill / click / snapshot 等，
        可寫或不寫 playwright-cli 前綴）。帳密與網域一律使用變數
        {{DOMAIN}} / {{USERNAME}} / {{PASSWORD}}，絕不寫入明文密碼。
        完整說明請執行 `StageCase --help`。
        """;

    /// <summary>
    /// 將 SKILL.md 安裝到指定目錄（目錄不存在會建立），回傳 SKILL.md 完整路徑。
    /// 若 targetDirectory 本身以 .md 結尾，視為目標檔案路徑。
    /// </summary>
    public static string InstallSkill(string targetDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetDirectory))
            throw new ArgumentException("安裝目錄不可空白。", nameof(targetDirectory));

        var full = Path.GetFullPath(targetDirectory.Trim());
        string filePath;
        if (full.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
        {
            filePath = full;
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        }
        else
        {
            Directory.CreateDirectory(full);
            filePath = Path.Combine(full, "SKILL.md");
        }
        File.WriteAllText(filePath, SkillText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return filePath;
    }

    /// <summary>啟動計畫：要執行的終端機（或 agent 本身）、參數、工作目錄與預覽字串。</summary>
    public sealed record AgentLaunchPlan(
        string FileName,
        IReadOnlyList<string> Arguments,
        string WorkingDirectory,
        string PromptFilePath,
        string DisplayCommand);

    /// <summary>
    /// 組裝啟動計畫。prompt 寫入暫存檔；agent 指令解析第一個 token 為執行檔、
    /// 其餘為參數（支援單/雙引號）。指令含 {prompt_file} 時替換為 prompt
    /// 檔案路徑，否則在參數尾端附加固定短句請 agent 閱讀該檔案。
    /// </summary>
    public static AgentLaunchPlan BuildPlan(string agentCommand, string prompt, string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(agentCommand))
            throw new ArgumentException("Agent 指令不可空白（例如 claude、codex、gemini）。", nameof(agentCommand));

        var workDir = string.IsNullOrWhiteSpace(workingDirectory)
            ? Directory.GetCurrentDirectory()
            : Path.GetFullPath(workingDirectory.Trim());

        var promptFile = Path.Combine(Path.GetTempPath(),
            $"stagecase-agent-prompt-{Guid.NewGuid():N}.txt");
        File.WriteAllText(promptFile, prompt ?? "",
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var tokens = Tokenize(agentCommand.Trim());
        if (tokens.Count == 0)
            throw new ArgumentException("Agent 指令不可空白（例如 claude、codex、gemini）。", nameof(agentCommand));

        var hasPlaceholder = tokens.Any(t => t.Contains(PromptFilePlaceholder, StringComparison.Ordinal));
        var agentArgs = tokens
            .Select(t => t.Replace(PromptFilePlaceholder, promptFile, StringComparison.Ordinal))
            .ToList();
        if (!hasPlaceholder)
        {
            // 固定短句 + 檔案路徑；prompt 原文只存在檔案裡，不進 shell 字串。
            agentArgs.Add($"請閱讀檔案「{promptFile}」並依其中指示執行；完成後回報結果。");
        }
        var agentExe = agentArgs[0];
        var agentRest = agentArgs.Skip(1).ToList();

        lock (_planAgentsLock)
            _planAgents[promptFile] = agentExe;

        if (OperatingSystem.IsWindows())
            return BuildWindowsPlan(agentExe, agentRest, workDir, promptFile);
        return BuildUnixPlan(agentExe, agentRest, workDir, promptFile);
    }

    private static AgentLaunchPlan BuildWindowsPlan(
        string agentExe, List<string> agentRest, string workDir, string promptFile)
    {
        // 經 cmd /k 執行：可跑 claude.cmd / codex.cmd 等 npm shim，
        // 且 agent 結束後視窗保留，方便看結果。參數以 ArgumentList 傳遞，
        // cmd 取 /k 之後的整段命令列執行，不需手工拼字串。
        var inner = new List<string> { "cmd.exe", "/k", agentExe };
        inner.AddRange(agentRest);

        var wt = FindOnPath("wt.exe");
        if (wt is not null)
        {
            var args = new List<string> { "-d", workDir };
            args.AddRange(inner);
            return new AgentLaunchPlan(wt, args, workDir, promptFile,
                "wt.exe -d " + QuoteWindowsArgument(workDir) + " " +
                string.Join(" ", inner.Select(QuoteWindowsArgument)));
        }
        return new AgentLaunchPlan("cmd.exe", inner.Skip(1).ToList(), workDir, promptFile,
            string.Join(" ", inner.Select(QuoteWindowsArgument)));
    }

    private static AgentLaunchPlan BuildUnixPlan(
        string agentExe, List<string> agentRest, string workDir, string promptFile)
    {
        var innerCommand = string.Join(" ",
            new[] { agentExe }.Concat(agentRest).Select(QuoteArgument));
        // 終端機內以 sh -c 執行；cd 與 agent 參數都經單引號跳脫。
        // agent 結束後停住等 Enter，避免視窗一閃而過看不到結果。
        var script =
            $"cd {QuoteArgument(workDir)} && {innerCommand}; " +
            "echo; echo '[StageCase] Agent 已結束，按 Enter 關閉視窗'; read _";

        (string Name, Func<string, List<string>> Args)[] terminals =
        {
            ("x-terminal-emulator", _ => new List<string> { "-e", "sh", "-c", script }),
            ("gnome-terminal", wd => new List<string> { $"--working-directory={wd}", "--", "sh", "-c", script }),
            ("konsole", wd => new List<string> { "--workdir", wd, "-e", "sh", "-c", script }),
            // xfce4-terminal 的 -e 接受一條命令字串（經 shell 執行），需整體跳脫。
            ("xfce4-terminal", wd => new List<string> { $"--working-directory={wd}", "-e", $"sh -c {QuoteArgument(script)}" }),
            ("xterm", _ => new List<string> { "-e", "sh", "-c", script }),
        };

        foreach (var (name, makeArgs) in terminals)
        {
            var path = FindOnPath(name);
            if (path is null) continue;
            var args = makeArgs(workDir);
            var display = name + " " + string.Join(" ", args.Select(QuoteArgument));
            return new AgentLaunchPlan(path, args, workDir, promptFile, display);
        }

        // 找不到終端機：直接執行 agent 本身，並在預覽字串註明。
        return new AgentLaunchPlan(agentExe, agentRest, workDir, promptFile,
            innerCommand + "  # 未找到終端機程式，將直接執行 agent（無新視窗）");
    }

    /// <summary>
    /// 檢查 agent 執行檔是否存在（PATH 或絕對/相對路徑），存在才開啟終端機。
    /// 工作目錄不存在時自動建立。回傳 (是否成功, 繁體中文說明)。
    /// </summary>
    public static (bool Ok, string Message) Launch(AgentLaunchPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        string agentExe;
        lock (_planAgentsLock)
            agentExe = _planAgents.TryGetValue(plan.PromptFilePath, out var recorded)
                ? recorded
                : plan.FileName;

        if (ResolveExecutable(agentExe) is null)
        {
            return (false,
                $"找不到 Agent 執行檔「{agentExe}」，請確認已安裝並在 PATH 中。" + Environment.NewLine +
                "安裝提示（擇一）：" + Environment.NewLine +
                "  claude：npm install -g @anthropic-ai/claude-code" + Environment.NewLine +
                "  codex ：npm install -g @openai/codex" + Environment.NewLine +
                "  gemini：npm install -g @google/gemini-cli" + Environment.NewLine +
                "也可以在設定中改填自訂指令（可含參數，或用 {prompt_file} 指定 prompt 檔案位置）。");
        }

        try
        {
            Directory.CreateDirectory(plan.WorkingDirectory);
        }
        catch (Exception ex)
        {
            return (false, $"無法建立工作目錄「{plan.WorkingDirectory}」：{ex.Message}");
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = plan.FileName,
                WorkingDirectory = plan.WorkingDirectory,
                UseShellExecute = false,
            };
            foreach (var arg in plan.Arguments)
                psi.ArgumentList.Add(arg);
            using var process = Process.Start(psi);
            if (process is null)
                return (false, $"無法啟動「{plan.FileName}」，請確認終端機程式可正常執行。");
            return (true,
                $"已在終端機啟動 Agent（{agentExe}），工作目錄：{plan.WorkingDirectory}。" +
                $"Prompt 檔案：{plan.PromptFilePath}");
        }
        catch (Exception ex)
        {
            return (false, $"啟動 Agent 失敗：{ex.Message}（指令：{plan.DisplayCommand}）");
        }
    }

    /// <summary>組裝給 agent 的繁體中文 prompt 範本（寫入暫存檔後由 agent 閱讀）。</summary>
    public static string BuildPrompt(
        string task, string? spaceName, string? caseTitle, string skillPath, string exePath)
    {
        var exe = string.IsNullOrWhiteSpace(exePath) ? "StageCase" : exePath.Trim();
        var sb = new StringBuilder();
        sb.AppendLine("你是 StageCase 的測試案例建置 Agent。StageCase 是 playwright-cli 測試案例管理系統，");
        sb.AppendLine("請透過它的 CLI 操作本機 SQLite 資料庫，建置測試案例與撰寫腳本。");
        sb.AppendLine();
        sb.AppendLine("## 任務");
        sb.AppendLine(string.IsNullOrWhiteSpace(task) ? "（未指定，請先查看現有 Space 與案例後回報建議）" : task.Trim());
        sb.AppendLine();
        sb.AppendLine("## 目前脈絡");
        sb.AppendLine(string.IsNullOrWhiteSpace(spaceName)
            ? "- Space：未指定，請先執行 space list 確認，或依任務建立。"
            : $"- Space：{spaceName.Trim()}");
        sb.AppendLine(string.IsNullOrWhiteSpace(caseTitle)
            ? "- 案例：未指定（可能是要新建案例）。"
            : $"- 案例：{caseTitle.Trim()}");
        if (!string.IsNullOrWhiteSpace(skillPath))
            sb.AppendLine($"- Skill 說明檔：{skillPath.Trim()}（請先閱讀，內含完整指令與腳本格式）");
        sb.AppendLine($"- StageCase 執行檔：{exe}");
        sb.AppendLine();
        sb.AppendLine("## StageCase CLI 用法摘要");
        sb.AppendLine("在 shell 執行（Windows 執行檔為 StageCase.exe；加上 --json 取得乾淨 JSON 供解析）：");
        sb.AppendLine();
        sb.AppendLine($"    \"{exe}\" space list --json");
        sb.AppendLine($"    \"{exe}\" case list --json");
        sb.AppendLine($"    \"{exe}\" case add --title \"案例標題\" --space \"Space 名稱\" --credential \"帳號組名稱\" --priority 高 --json");
        sb.AppendLine($"    \"{exe}\" script add --case <案例id> --name \"腳本名稱\" --type cli --file <腳本檔> --json");
        sb.AppendLine($"    \"{exe}\" case show <案例id> --json");
        sb.AppendLine();
        sb.AppendLine("其他指令：space add/update/delete、case update/delete、script list/show/update/delete、");
        sb.AppendLine("skill path/install。完整說明執行 --help。錯誤訊息在 stderr，exit code 非 0 表示失敗。");
        sb.AppendLine();
        sb.AppendLine("## 腳本規則");
        sb.AppendLine("- 腳本每行一條 playwright-cli 指令（open / fill / click / snapshot / screenshot / close 等），");
        sb.AppendLine("  可寫或不寫 playwright-cli 前綴；# 開頭為註解。");
        sb.AppendLine("- 網域與帳密一律使用變數 {{DOMAIN}} / {{USERNAME}} / {{PASSWORD}}，");
        sb.AppendLine("  例如：open {{DOMAIN}}/login、fill \"getByLabel('Password')\" \"{{PASSWORD}}\"。");
        sb.AppendLine("- 絕對禁止把明文密碼寫進腳本、案例說明或任何檔案；CLI 也不會輸出密碼。");
        sb.AppendLine("- 腳本內容較長時先寫成暫存檔，再用 script add --file 匯入，避免 shell 跳脫問題。");
        sb.AppendLine();
        sb.AppendLine("## 工作流程");
        sb.AppendLine("1. space list --json 確認 Space 與帳號組（只有 label/username，沒有密碼）。");
        sb.AppendLine("2. case list --json 避免重複建立相同案例。");
        sb.AppendLine("3. case add 建立案例（記下回傳的 id），script add 寫入腳本。");
        sb.AppendLine("4. case show <id> --json 驗證案例與腳本清單正確。");
        sb.AppendLine("5. 回報建立/修改的案例 id、腳本 id 與內容摘要；不要回報任何密碼。");
        return sb.ToString();
    }

    /// <summary>
    /// POSIX shell 參數跳脫：安全字元直接回傳，其餘以單引號包覆，
    /// 內部單引號以 '\'' 形式跳脫。供 Linux 終端機命令與測試使用。
    /// </summary>
    public static string QuoteArgument(string arg)
    {
        if (string.IsNullOrEmpty(arg))
            return "''";
        if (arg.All(c => char.IsAsciiLetterOrDigit(c) || "_@%+=:,./-".Contains(c)))
            return arg;
        return "'" + arg.Replace("'", "'\\''") + "'";
    }

    /// <summary>Windows 命令列參數跳脫（僅供 DisplayCommand 預覽；實際傳遞用 ArgumentList）。</summary>
    private static string QuoteWindowsArgument(string arg)
    {
        if (arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return arg;
        var sb = new StringBuilder("\"");
        var backslashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            if (c == '"')
            {
                sb.Append('\\', backslashes * 2 + 1).Append('"');
            }
            else
            {
                sb.Append('\\', backslashes).Append(c);
            }
            backslashes = 0;
        }
        sb.Append('\\', backslashes * 2).Append('"');
        return sb.ToString();
    }

    /// <summary>解析 agent 指令字串為 token，支援單/雙引號與反斜線跳脫引號。</summary>
    private static List<string> Tokenize(string command)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var hasCurrent = false;
        char? quote = null;

        for (var i = 0; i < command.Length; i++)
        {
            var c = command[i];
            if (quote is not null)
            {
                if (c == quote.Value)
                {
                    quote = null;
                }
                else if (c == '\\' && quote.Value == '"' && i + 1 < command.Length &&
                         (command[i + 1] == '"' || command[i + 1] == '\\'))
                {
                    current.Append(command[++i]);
                }
                else
                {
                    current.Append(c);
                }
                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                hasCurrent = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (hasCurrent || current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasCurrent = false;
                }
            }
            else
            {
                current.Append(c);
                hasCurrent = true;
            }
        }
        if (hasCurrent || current.Length > 0)
            tokens.Add(current.ToString());
        return tokens;
    }

    /// <summary>在 PATH 中尋找執行檔（Windows 依 PATHEXT 補副檔名），找不到回傳 null。</summary>
    private static string? FindOnPath(string fileName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Path.HasExtension(fileName) ? new[] { "" } : Array.Empty<string>())
                .Concat((Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT;.COM")
                    .Split(';', StringSplitOptions.RemoveEmptyEntries))
                .ToArray()
            : new[] { "" };

        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (trimmed.Length == 0) continue;
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(trimmed, fileName + ext.ToLowerInvariant());
                if (IsExecutableFile(candidate))
                    return candidate;
                // PATHEXT 副檔名大小寫不敏感；再試原始大小寫組合。
                candidate = Path.Combine(trimmed, fileName + ext);
                if (IsExecutableFile(candidate))
                    return candidate;
            }
        }
        return null;
    }

    /// <summary>解析執行檔：含路徑分隔符時直接檢查該路徑，否則查 PATH。</summary>
    private static string? ResolveExecutable(string exe)
    {
        if (string.IsNullOrWhiteSpace(exe))
            return null;
        exe = exe.Trim();
        if (exe.Contains(Path.DirectorySeparatorChar) || exe.Contains(Path.AltDirectorySeparatorChar))
        {
            if (IsExecutableFile(exe))
                return exe;
            if (OperatingSystem.IsWindows() && !Path.HasExtension(exe))
            {
                foreach (var ext in new[] { ".exe", ".cmd", ".bat", ".com" })
                    if (IsExecutableFile(exe + ext))
                        return exe + ext;
            }
            return null;
        }
        return FindOnPath(exe);
    }

    private static bool IsExecutableFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            if (OperatingSystem.IsWindows())
                return true;
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute |
                            UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }
}
