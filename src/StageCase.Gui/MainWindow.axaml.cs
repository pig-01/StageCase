using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace StageCase.Gui;

public partial class MainWindow : Window
{
    private readonly Db _db;
    private readonly Runner _runner;
    private readonly RecorderService _recorder = new();
    private bool _loading;
    private long? _currentCaseId;
    private long? _currentScriptId;
    private readonly Dictionary<(long? CaseId, long? ScriptId), ScriptEditorDraft> _scriptDrafts = new();
    private (long? CaseId, long? ScriptId) _editorKey;
    private ScriptEditorDraft? _editorBaseline;
    private bool _renderingEditor;
    private bool _recording;
    private ((long? CaseId, long? ScriptId) Key, string Script)? _recordingPreview;

    private sealed record ScriptEditorDraft(string Name, string Type, string Version, string Content);
    private static readonly ScriptEditorDraft EmptyScript = new("", "cli", "", "");

    private CancellationTokenSource? _runCts;
    private CancellationTokenSource? _batchCts;
    private long? _currentSpaceId;
    private long? _currentCredentialId;
    private long? _lastBatchId;
    private string? _lastReportPath;

    public ObservableCollection<CaseVm> Cases { get; } = new();
    public ObservableCollection<ScriptVm> Scripts { get; } = new();
    public ObservableCollection<RunVm> Runs { get; } = new();
    public ObservableCollection<SpaceVm> Spaces { get; } = new();
    public ObservableCollection<CredentialVm> Credentials { get; } = new();
    public ObservableCollection<BatchCaseVm> BatchCases { get; } = new();

    public MainWindow()
    {
        _db = new Db(Db.ResolveDefaultPath());
        _runner = new Runner(_db);
        AvaloniaXamlLoader.Load(this);
        LoadAppIcon();

        Combo("StatusFilter").ItemsSource = new[] { "全部狀態", "啟用", "停用", "草稿" };
        Combo("StatusFilter").SelectedIndex = 0;
        Combo("PriorityFilter").ItemsSource = new[] { "全部優先級", "高", "中", "低" };
        Combo("PriorityFilter").SelectedIndex = 0;
        Combo("CasePriorityBox").ItemsSource = new[] { "高", "中", "低" };
        Combo("CaseStatusBox").ItemsSource = new[] { "啟用", "停用", "草稿" };
        Combo("ScriptTypeBox").ItemsSource = new[] { "cli", "run-code" };
        Combo("BatchStatusFilter").ItemsSource = new[] { "全部狀態", "啟用", "停用", "草稿" };
        Combo("BatchStatusFilter").SelectedIndex = 0;
        Combo("BatchPriorityFilter").ItemsSource = new[] { "全部優先級", "高", "中", "低" };
        Combo("BatchPriorityFilter").SelectedIndex = 0;
        Combo("ImportStrategyCombo").ItemsSource = new[] { "覆蓋", "略過", "另存新案例" };
        Combo("ImportStrategyCombo").SelectedIndex = 0;

        List("CaseList").ItemsSource = Cases;
        Combo("ScriptCombo").ItemsSource = Scripts;
        List("RunList").ItemsSource = Runs;
        List("SpaceList").ItemsSource = Spaces;
        List("CredentialList").ItemsSource = Credentials;
        List("BatchCaseList").ItemsSource = BatchCases;

        List("CaseList").SelectionChanged += (_, _) =>
        {
            if (!_loading && List("CaseList").SelectedItem is CaseVm vm) { LoadCase(vm.Case); ShowPage(0); }
        };
        Combo("ScriptCombo").SelectionChanged += (_, _) =>
        {
            if (!_loading && Combo("ScriptCombo").SelectedItem is ScriptVm vm) LoadScript(vm.Script);
        };
        List("RunList").SelectionChanged += (_, _) =>
        {
            if (List("RunList").SelectedItem is RunVm vm) ShowRunDetail(vm.Run.Id);
        };
        Box("SearchBox").PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty && !_loading) RefreshCases(_currentCaseId); };
        Combo("StatusFilter").SelectionChanged += (_, _) => { if (!_loading) RefreshCases(_currentCaseId); };
        Combo("PriorityFilter").SelectionChanged += (_, _) => { if (!_loading) RefreshCases(_currentCaseId); };

        Btn("AddCaseButton").Click += async (_, _) => await NewCaseFromUiAsync();
        Btn("SaveCaseButton").Click += (_, _) => SaveCase();
        Btn("DeleteCaseButton").Click += async (_, _) => await DeleteCaseAsync();
        Btn("AddScriptButton").Click += (_, _) => NewScript();
        Btn("SaveScriptButton").Click += (_, _) => SaveScript();
        Btn("DeleteScriptButton").Click += async (_, _) => await DeleteScriptAsync();
        Btn("RunButton").Click += async (_, _) => await RunCurrentScriptAsync();
        Btn("CancelRunButton").Click += (_, _) => _runCts?.Cancel();
        Btn("OpenRecordTabButton").Click += (_, _) => C<TabControl>("CaseToolTabs").SelectedIndex = 1;
        Btn("StartRecordButton").Click += async (_, _) => await StartRecordingAsync();
        Btn("StopRecordButton").Click += async (_, _) => await StopRecordingAsync();
        Btn("ApplyRecordingButton").Click += async (_, _) => await ApplyRecordingAsync();
        Btn("AddUrlCheckButton").Click += (_, _) => AddUrlCheck();
        foreach (var field in new[] { "ScriptNameBox", "ScriptVersionBox", "ScriptBox" })
            Box(field).TextChanged += (_, _) => UpdateScriptEditorState();
        Combo("ScriptTypeBox").SelectionChanged += (_, _) => UpdateScriptEditorState();
        Btn("RefreshRunsButton").Click += (_, _) => RefreshRuns();
        Btn("SaveSettingsButton").Click += (_, _) => SaveSettings();
        Combo("CaseSpaceCombo").SelectionChanged += (_, _) => { if (!_loading) OnCaseSpaceChanged(); };
        Combo("CaseCredentialCombo").SelectionChanged += (_, _) =>
        {
            if (!_loading) { ClearTrialSecrets(); UpdateCaseTarget(); }
        };
        Btn("InsertDomainButton").Click += (_, _) => InsertVariable("{{DOMAIN}}");
        Btn("InsertBaseUrlButton").Click += (_, _) => InsertVariable("{{BASE_URL}}");
        Btn("InsertUsernameButton").Click += (_, _) => InsertVariable("{{USERNAME}}");
        Btn("InsertPasswordButton").Click += (_, _) => InsertVariable("{{PASSWORD}}");
        List("SpaceList").SelectionChanged += (_, _) =>
        {
            if (!_loading && List("SpaceList").SelectedItem is SpaceVm vm && vm.Space is not null) LoadSpace(vm.Space);
        };
        List("CredentialList").SelectionChanged += (_, _) =>
        {
            if (!_loading && List("CredentialList").SelectedItem is CredentialVm vm && vm.Credential is not null) LoadCredential(vm.Credential);
        };
        Btn("AddSpaceButton").Click += (_, _) => NewSpace();
        Btn("SaveSpaceButton").Click += (_, _) => SaveSpace();
        Btn("DeleteSpaceButton").Click += async (_, _) => await DeleteSpaceAsync();
        Btn("AddCredentialButton").Click += (_, _) => NewCredential();
        Btn("SaveCredentialButton").Click += (_, _) => SaveCredential();
        Btn("DeleteCredentialButton").Click += async (_, _) => await DeleteCredentialAsync();
        C<CheckBox>("ShowCredentialPasswordCheck").IsCheckedChanged += (_, _) =>
            Box("CredentialPasswordBox").PasswordChar = C<CheckBox>("ShowCredentialPasswordCheck").IsChecked == true ? '\0' : '•';
        Combo("BatchStatusFilter").SelectionChanged += (_, _) => { if (!_loading) RefreshBatchCases(); };
        Combo("BatchPriorityFilter").SelectionChanged += (_, _) => { if (!_loading) RefreshBatchCases(); };
        Box("BatchTagBox").PropertyChanged += (_, e) => { if (e.Property == TextBox.TextProperty && !_loading) RefreshBatchCases(); };
        Btn("RunBatchButton").Click += async (_, _) => await RunBatchAsync();
        Btn("CancelBatchButton").Click += (_, _) => _batchCts?.Cancel();
        Btn("RegenerateReportButton").Click += (_, _) => RegenerateReport();
        Btn("OpenReportButton").Click += (_, _) => OpenPath(_lastReportPath);
        Btn("OpenReportFolderButton").Click += (_, _) => OpenPath(PdfReportGenerator.DefaultReportsDirectory());
        Btn("ExportFolderButton").Click += async (_, _) => await ExportFolderWithDialogAsync();
        Btn("ImportFolderButton").Click += async (_, _) => await ImportFolderWithDialogAsync();
        Btn("ExportJsonButton2").Click += async (_, _) => await ExportWithDialogAsync();
        Btn("ImportJsonButton2").Click += async (_, _) => await ImportWithDialogAsync();
        Btn("SaveGitSettingsButton").Click += (_, _) => SaveGitSettings();
        Btn("GitCloneButton").Click += async (_, _) => await GitCloneAsync();
        Btn("GitPullButton").Click += async (_, _) => await GitPullAsync();
        Btn("GitPushButton").Click += async (_, _) => await GitPushAsync();
        Btn("GitStatusButton").Click += async (_, _) => await GitStatusAsync();
        Box("GitUrlBox").TextChanged += (_, _) => UpdateGitProvider();

        // 頂部 Action 導覽（畫面切換）
        Btn("NavCaseButton").Click += (_, _) => ShowPage(0);
        Btn("NavSpacesButton").Click += (_, _) => ShowPage(1);
        Btn("NavBatchButton").Click += (_, _) => ShowPage(2);
        Btn("NavShareButton").Click += (_, _) => ShowPage(3);
        Btn("NavAgentButton").Click += (_, _) => ShowPage(4);
        Btn("NavHistoryButton").Click += (_, _) => { RefreshRuns(); ShowPage(5); };
        Btn("NavSettingsButton").Click += (_, _) => ShowPage(6);
        Combo("BatchSpaceCombo").SelectionChanged += (_, _) =>
        {
            if (!_loading && Combo("BatchSpaceCombo").SelectedItem is SpaceVm vm && vm.Space is not null)
            {
                _loading = true;
                List("SpaceList").SelectedItem = Spaces.FirstOrDefault(x => x.Id == vm.Id);
                _loading = false;
                LoadSpace(vm.Space);
            }
        };
        InitAgentPage();
        InitCaseManager();
        ShowPage(0);

        LoadSettings();
        LoadGitSettings();
        RefreshSpaces();
        RefreshAll();
        Opened += async (_, _) => await HandleAutomationArgsAsync();
    }

    // ---------- control helpers ----------
    private T C<T>(string name) where T : Control => this.FindControl<T>(name)!;
    private TextBox Box(string n) => C<TextBox>(n);
    private TextBlock Text(string n) => C<TextBlock>(n);
    private Button Btn(string n) => C<Button>(n);
    private ComboBox Combo(string n) => C<ComboBox>(n);
    private ListBox List(string n) => C<ListBox>(n);
    private string ComboText(string n) => Combo(n).SelectedItem as string ?? "";
    private void SetCombo(string n, string value)
    {
        var items = (Combo(n).ItemsSource as IEnumerable<string>)?.ToList() ?? new();
        Combo(n).SelectedIndex = Math.Max(0, items.IndexOf(value));
    }
    private void Message(string msg) => Text("MessageText").Text = msg;
    private void AppendOutput(string line)
    {
        var box = Box("OutputBox");
        box.Text = (box.Text ?? "") + line + "\n";
        box.CaretIndex = box.Text.Length;
    }

    // ---------- refresh / load ----------
    public void RefreshAll(long? selectCaseId = null)
    {
        RefreshStats();
        RefreshCases(selectCaseId);
        RefreshRuns();
    }

    private void RefreshStats()
    {
        var (cases, scripts, runs, pass, fail) = _db.DashboardCounts();
        Text("StatTotal").Text = cases.ToString();
        Text("StatPass").Text = pass.ToString();
        Text("StatFail").Text = fail.ToString();
        var recent = _db.QueryRuns(1).FirstOrDefault();
        Text("RecentRunText").Text = recent is null
            ? $"腳本 {scripts} 個 · 尚無執行紀錄"
            : $"腳本 {scripts} 個 · 執行 {runs} 次\n最近：{recent.ScriptName}（{recent.Status}，{recent.StartedAt}）";
    }

    public void RefreshCases(long? selectId = null)
    {
        var status = ComboText("StatusFilter");
        var priority = ComboText("PriorityFilter");
        var list = _db.QueryCases(Box("SearchBox").Text,
            status.StartsWith("全部") ? null : status,
            priority.StartsWith("全部") ? null : priority);
        _loading = true;
        Cases.Clear();
        foreach (var c in list) Cases.Add(new CaseVm(c));
        var target = Cases.FirstOrDefault(c => c.Id == selectId) ?? Cases.FirstOrDefault();
        List("CaseList").SelectedItem = target;
        _loading = false;
        if (target is not null) LoadCase(target.Case);
        else
        {
            _currentCaseId = null;
            Text("DetailTitle").Text = "尚無測試案例";
            Message("按「＋ 新增案例」建立第一筆案例。");
            RefreshScripts(null);
        }
        RefreshStats();
    }

    private void LoadCase(TestCase c)
    {
        if (_currentCaseId != c.Id) ClearTrialSecrets();
        _currentCaseId = c.Id;
        Text("DetailTitle").Text = c.Title;
        Box("CaseTitleBox").Text = c.Title;
        Box("CaseDescBox").Text = c.Description;
        Box("CaseTagsBox").Text = c.Tags;
        SetCombo("CasePriorityBox", c.Priority);
        SetCombo("CaseStatusBox", c.Status);
        Message($"建立 {c.CreatedAt} · 更新 {c.UpdatedAt}");
        RefreshCaseSpaceCombos(c.SpaceId, c.CredentialId);
        RefreshScripts(c.Id);
    }

    private void RefreshScripts(long? caseId, long? selectScriptId = null)
    {
        RememberScriptDraft();
        var list = caseId.HasValue ? _db.QueryScripts(null, caseId.Value) : new List<ScriptItem>();
        var preferNewDraft = selectScriptId is null && _scriptDrafts.ContainsKey((caseId, null));
        _loading = true;
        Scripts.Clear();
        foreach (var s in list) Scripts.Add(new ScriptVm(s));
        var target = preferNewDraft ? null : Scripts.FirstOrDefault(s => s.Script.Id ==
            (selectScriptId ?? (_editorKey.CaseId == caseId ? _editorKey.ScriptId : null))) ?? Scripts.FirstOrDefault();
        Combo("ScriptCombo").SelectedItem = target;
        _loading = false;
        if (target is not null) LoadScript(target.Script);
        else ShowScriptEditor((caseId, null), EmptyScript);
    }

    private void LoadScript(ScriptItem s) => ShowScriptEditor((_currentCaseId, s.Id),
        new(s.Name, s.ScriptType, s.VersionNote, s.Content));

    private ScriptEditorDraft ReadScriptEditor() => new(Box("ScriptNameBox").Text ?? "",
        ComboText("ScriptTypeBox"), Box("ScriptVersionBox").Text ?? "", Box("ScriptBox").Text ?? "");

    private void RememberScriptDraft()
    {
        if (_editorBaseline is null) return;
        var value = ReadScriptEditor();
        if (value == _editorBaseline) _scriptDrafts.Remove(_editorKey);
        else _scriptDrafts[_editorKey] = value;
    }

    private void ShowScriptEditor((long? CaseId, long? ScriptId) key, ScriptEditorDraft baseline)
    {
        RememberScriptDraft();
        if (_editorKey != key)
        {
            _recordingPreview = null;
            Text("RecordState").Text = "尚未錄製";
            Text("RunState").Text = "尚未執行";
            Box("OutputBox").Text = "試跑不會儲存案例或腳本。每步結果會寫入執行歷史。";
            Box("ExpectedUrlBox").Text = "";
        }
        _editorKey = key;
        _currentScriptId = key.ScriptId;
        _editorBaseline = baseline;
        WriteScriptEditor(_scriptDrafts.GetValueOrDefault(key) ?? baseline);
    }

    private void WriteScriptEditor(ScriptEditorDraft value)
    {
        _renderingEditor = true;
        Box("ScriptNameBox").Text = value.Name;
        Box("ScriptVersionBox").Text = value.Version;
        SetCombo("ScriptTypeBox", value.Type);
        Box("ScriptBox").Text = value.Content;
        _renderingEditor = false;
        UpdateScriptEditorState();
    }

    private void UpdateScriptEditorState()
    {
        if (_renderingEditor || _editorBaseline is null) return;
        var value = ReadScriptEditor();
        Text("DraftStatusText").Text = value != _editorBaseline
            ? "未儲存草稿 · 可試跑 · 切換案例時保留至本次程式關閉"
            : _currentScriptId.HasValue ? "已儲存版本 · 試跑不會覆蓋" : "尚無已儲存腳本 · 可先錄製或直接編輯";
        var canCheck = value.Type == "cli" && _runCts is null && !_recording;
        Box("ExpectedUrlBox").IsEnabled = canCheck;
        Btn("AddUrlCheckButton").IsEnabled = canCheck;
        var lines = value.Content.Split('\n');
        Text("UrlCheckStatusText").Text = value.Type != "cli"
            ? "網址驗證適用於 CLI 腳本；run-code 請在程式碼中處理。"
            : lines.Any(line => line.TrimStart().StartsWith("# [未轉換]", StringComparison.Ordinal))
                ? "仍有未轉換步驟，請檢閱；結果會標為待確認。"
                : lines.Any(line => line.TrimStart().StartsWith("assert-url ", StringComparison.Ordinal))
                    ? "已加入網址驗證。試跑會核對目前頁面。"
                    : "尚無網址驗證；只執行操作不能確認測試通過。";
        var hasPreview = _recordingPreview is { } preview && preview.Key == _editorKey;
        Btn("ApplyRecordingButton").IsVisible = hasPreview;
        Btn("ApplyRecordingButton").IsEnabled = hasPreview && !_recording && _runCts is null;
    }

    private bool AddUrlCheck()
    {
        if (ComboText("ScriptTypeBox") != "cli" || _recording || _runCts is not null) return false;
        var input = Box("ExpectedUrlBox").Text?.Trim() ?? "";
        if (input.Any(char.IsControl) || input.Contains('"') || input.Contains('\\') ||
            !Uri.TryCreate(input, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(url.Host) || !string.IsNullOrEmpty(url.UserInfo))
        {
            Text("UrlCheckStatusText").Text = "請輸入完整的 HTTP(S) 網址，不要包含帳密或權杖。";
            Box("ExpectedUrlBox").Focus();
            return false;
        }
        var editor = Box("ScriptBox");
        var lines = (editor.Text ?? "").Replace("\r\n", "\n").TrimEnd().Split('\n').ToList();
        // Still verify the current page if the script ends by closing its browser.
        var last = lines.FindLastIndex(line => line.Trim().Length > 0 && !line.TrimStart().StartsWith('#'));
        var command = $"assert-url \"{url.AbsoluteUri}\"";
        if (last >= 0 && lines[last].Trim() is ("close" or "playwright-cli close"))
            lines.Insert(last, command);
        else
            lines.Add(command);
        editor.Text = string.Join("\n", lines).TrimStart('\n');
        Box("ExpectedUrlBox").Text = "";
        UpdateScriptEditorState();
        return true;
    }

    private void RefreshRuns()
    {
        var selectedId = (List("RunList").SelectedItem as RunVm)?.Run.Id;
        Runs.Clear();
        foreach (var r in _db.QueryRuns(100)) Runs.Add(new RunVm(r));
        List("RunList").SelectedItem = Runs.FirstOrDefault(r => r.Run.Id == selectedId) ?? Runs.FirstOrDefault();
        if (List("RunList").SelectedItem is RunVm vm) ShowRunDetail(vm.Run.Id);
        RefreshStats();
    }

    private void ShowRunDetail(long runId)
    {
        var run = _db.GetRun(runId);
        if (run is null) return;
        var lines = new List<string>
        {
            $"執行 #{run.Id}：{run.ScriptName}",
            $"狀態：{run.Status}  開始：{run.StartedAt}  結束：{run.FinishedAt}  耗時：{run.DurationMs} ms",
            ""
        };
        foreach (var step in run.Steps ?? new())
        {
            lines.Add($"[{step.StepOrder}] $ {step.Command}");
            if (!string.IsNullOrEmpty(step.Stdout)) lines.Add(step.Stdout.TrimEnd());
            if (!string.IsNullOrEmpty(step.Stderr)) lines.Add(step.Stderr.TrimEnd());
            lines.Add($"    → {step.Status}（exit code {(step.ExitCode?.ToString() ?? "-")}，{step.DurationMs} ms）");
        }
        if (!string.IsNullOrEmpty(run.Error)) lines.Add("\n錯誤：" + run.Error);
        Box("RunDetailBox").Text = string.Join("\n", lines);
        Box("RunDetailBox").CaretIndex = 0;
    }

    // ---------- case / script CRUD ----------
    private async Task<bool> NewCaseFromUiAsync()
    {
        RememberScriptDraft();
        if ((_scriptDrafts.ContainsKey((null, null)) ||
                (_currentCaseId is null && !string.IsNullOrWhiteSpace(Box("CaseTitleBox").Text))) &&
            !await ConfirmAsync("新增案例", "開始新案例會捨棄尚未儲存的新案例草稿。要繼續嗎？"))
            return false;
        NewCase();
        return true;
    }

    public void NewCase()
    {
        _scriptDrafts.Remove((null, null));
        if (_editorKey == (null, null))
        {
            _editorBaseline = null;
            _recordingPreview = null;
        }
        ClearTrialSecrets();
        _currentCaseId = null;
        _loading = true; List("CaseList").SelectedItem = null; _loading = false;
        Text("DetailTitle").Text = "新測試案例";
        Box("CaseTitleBox").Text = "";
        Box("CaseDescBox").Text = "";
        Box("CaseTagsBox").Text = "";
        SetCombo("CasePriorityBox", "中");
        SetCombo("CaseStatusBox", "啟用");
        Message("填寫後按「儲存案例」。");
        RefreshCaseSpaceCombos(null, null);
        RefreshScripts(null);
    }

    public long? SaveCase()
    {
        try
        {
            var input = new TestCaseInput(Box("CaseTitleBox").Text ?? "", Box("CaseDescBox").Text,
                ComboText("CasePriorityBox"), Box("CaseTagsBox").Text, ComboText("CaseStatusBox"),
                (Combo("CaseSpaceCombo").SelectedItem as SpaceVm)?.Id,
                (Combo("CaseCredentialCombo").SelectedItem as CredentialVm)?.Id);
            long id;
            if (_currentCaseId.HasValue)
            {
                if (!_db.UpdateCase(_currentCaseId.Value, input)) { Message("找不到此案例，可能已被刪除。"); return null; }
                id = _currentCaseId.Value;
            }
            else
            {
                id = _db.CreateCase(input);
                RememberScriptDraft();
                if (_scriptDrafts.Remove((null, null), out var draft))
                    _scriptDrafts[(id, null)] = draft;
                _editorBaseline = null;
            }
            RefreshCases(id);
            Message("案例已儲存到 SQLite。");
            return id;
        }
        catch (Exception ex) { Message("儲存案例失敗：" + ex.Message); return null; }
    }

    public async Task<bool> DeleteCaseAsync(Func<Task<bool>>? confirm = null)
    {
        if (!_currentCaseId.HasValue) { Message("請先選取要刪除的案例。"); return false; }
        var title = Box("CaseTitleBox").Text;
        var ok = confirm is not null ? await confirm()
            : await ConfirmAsync("刪除案例", $"確定要刪除案例「{title}」嗎？\n關聯腳本會保留但解除關聯，此動作無法復原。");
        if (!ok) { Message("已取消刪除。"); return false; }
        var id = _currentCaseId.Value;
        var deleted = _db.DeleteCase(id);
        if (deleted)
        {
            foreach (var key in _scriptDrafts.Keys.Where(key => key.CaseId == id).ToList())
                _scriptDrafts.Remove(key);
            _editorBaseline = null;
        }
        RefreshCases();
        Message(deleted ? "案例已刪除。" : "找不到此案例。");
        return deleted;
    }

    public void NewScript()
    {
        _loading = true;
        Combo("ScriptCombo").SelectedItem = null;
        _loading = false;
        var key = (_currentCaseId, (long?)null);
        ShowScriptEditor(key, EmptyScript);
        if (ReadScriptEditor() == EmptyScript)
            WriteScriptEditor(new("新腳本", "cli", "v1", ""));
        Message("可以先錄製或編輯，試跑不會儲存草稿。");
    }

    public long? SaveScript()
    {
        try
        {
            if (!_currentCaseId.HasValue)
            {
                var caseId = SaveCase();
                if (!caseId.HasValue) return null;
            }
            var input = new ScriptInput(_currentCaseId, Box("ScriptNameBox").Text ?? "",
                ComboText("ScriptTypeBox"), Box("ScriptBox").Text ?? "", Box("ScriptVersionBox").Text);
            long id;
            if (_currentScriptId.HasValue)
            {
                if (!_db.UpdateScript(_currentScriptId.Value, input)) { Message("找不到此腳本，可能已被刪除。"); return null; }
                id = _currentScriptId.Value;
            }
            else id = _db.CreateScript(input);
            var keepCase = _currentCaseId;
            _scriptDrafts.Remove(_editorKey);
            _editorBaseline = null;
            RefreshCases(keepCase);
            RefreshScripts(keepCase, id);
            Message("腳本已儲存到 SQLite。");
            return id;
        }
        catch (Exception ex) { Message("儲存腳本失敗：" + ex.Message); return null; }
    }

    public async Task<bool> DeleteScriptAsync(Func<Task<bool>>? confirm = null)
    {
        if (!_currentScriptId.HasValue) { Message("請先選取要刪除的腳本。"); return false; }
        var ok = confirm is not null ? await confirm()
            : await ConfirmAsync("刪除腳本", $"確定要刪除腳本「{Box("ScriptNameBox").Text}」嗎？此動作無法復原。");
        if (!ok) { Message("已取消刪除。"); return false; }
        var deleted = _db.DeleteScript(_currentScriptId.Value);
        if (deleted)
        {
            _scriptDrafts.Remove(_editorKey);
            _editorBaseline = null;
        }
        RefreshCases(_currentCaseId);
        Message(deleted ? "腳本已刪除。" : "找不到此腳本。");
        return deleted;
    }

    // ---------- run ----------
    public async Task<RunItem?> RunCurrentScriptAsync()
    {
        if (_runCts is not null || _recording || _batchCts is not null) return null;
        var draft = ReadScriptEditor();
        if (string.IsNullOrWhiteSpace(draft.Content))
        {
            Message("先錄製或輸入腳本，再試跑。");
            Box("ScriptBox").Focus();
            return null;
        }
        var name = string.IsNullOrWhiteSpace(draft.Name) ? "未命名腳本" : draft.Name.Trim();
        var script = new ScriptItem(0, _currentCaseId, null, name + "（試跑）",
            draft.Type, draft.Content, draft.Version, "", "");
        // Use the selections shown on this page, even if the user hasn't saved the case yet.
        var context = new TestCase(_currentCaseId ?? 0, "", "", "", "", "", "", "",
            SpaceId: (Combo("CaseSpaceCombo").SelectedItem as SpaceVm)?.Id,
            CredentialId: (Combo("CaseCredentialCombo").SelectedItem as CredentialVm)?.Id);
        var variables = CaseVariables.Build(_db, context, Box("PasswordBox").Text, Box("SecretBox").Text);

        C<TabControl>("CaseToolTabs").SelectedIndex = 0;
        _runCts = new CancellationTokenSource();
        SetCaseInteractionBusy(true);
        Btn("CancelRunButton").IsEnabled = true;
        Text("RunState").Text = "執行中…";
        Box("OutputBox").Text = $"開始執行「{script.Name}」\n";
        try
        {
            var run = await _runner.RunScriptAsync(script, variables,
                line => Dispatcher.UIThread.Post(() => AppendOutput(line)), _runCts.Token);
            // 以資料庫中的完整紀錄為準重繪輸出（已遮罩敏感值）
            Box("OutputBox").Text = run.Output;
            Box("OutputBox").CaretIndex = (Box("OutputBox").Text ?? "").Length;
            Text("RunState").Text = run.Status switch
            {
                "通過" => $"✓ 通過（{run.DurationMs} ms）",
                "已取消" => "已取消",
                "待確認" => $"待確認（{run.DurationMs} ms）",
                _ => $"✗ 失敗（{run.DurationMs} ms）"
            };
            if (!string.IsNullOrEmpty(run.Error)) Message(run.Error.Split('\n')[0]);
            RefreshRuns();
            return run;
        }
        catch (Exception ex)
        {
            Text("RunState").Text = "執行錯誤";
            AppendOutput("執行錯誤：" + ex.Message);
            return null;
        }
        finally
        {
            Btn("CancelRunButton").IsEnabled = false;
            _runCts.Dispose(); _runCts = null;
            SetCaseInteractionBusy(false);
        }
    }

    // ---------- recording ----------
    private void ConfigureRecorder()
    {
        var s = _db.GetSettings();
        _recorder.CliPath = s.PlaywrightCliPath;
        _recorder.WorkingDirectory = s.WorkingDirectory;
        _recorder.TimeoutSeconds = Math.Max(120, s.TimeoutSeconds);
    }

    public async Task<bool> StartRecordingAsync()
    {
        if (_recording || _runCts is not null || _batchCts is not null) return false;
        var url = Box("RecordUrlBox").Text?.Trim() ?? "";
        if (!Uri.TryCreate(url, UriKind.Absolute, out var start) || start.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(start.Host) || !string.IsNullOrEmpty(start.UserInfo))
        {
            Text("RecordState").Text = "請輸入完整的 HTTP(S) 起始網址";
            return false;
        }
        ConfigureRecorder();
        Text("RecordState").Text = "開啟瀏覽器中…";
        SetRecordButtons(recording: true, busy: true);
        var result = await _recorder.StartAsync(url);
        if (!result.Success)
        {
            Text("RecordState").Text = "錄製失敗";
            Text("RunState").Text = "錄製失敗";
            Box("OutputBox").Text = result.Describe("開始錄製");
            SetRecordButtons(recording: false, busy: false);
            return false;
        }
        Text("RecordState").Text = "● 錄製中…請在瀏覽器操作，完成後按「停止錄製」";
        Box("OutputBox").Text = "錄製中。請在開啟的瀏覽器中操作，完成後按「停止錄製」。";
        SetRecordButtons(recording: true, busy: false);
        return true;
    }

    public async Task<bool> StopRecordingAsync()
    {
        if (!_recording || !Btn("StopRecordButton").IsEnabled) return false;
        Text("RecordState").Text = "停止錄製中…";
        SetRecordButtons(recording: true, busy: true);
        var result = await _recorder.StopAsync();
        SetRecordButtons(recording: false, busy: false);
        if (!result.Success)
        {
            Text("RecordState").Text = "錄製失敗";
            Text("RunState").Text = "錄製失敗";
            Box("OutputBox").Text = result.Describe("停止錄製");
            return false;
        }
        var code = result.Stdout.Trim();
        var knownCred = (Combo("CaseCredentialCombo").SelectedItem as CredentialVm)?.Credential;
        var converted = PlaywrightCodeConverter.Convert(code, knownCred?.Username, knownCred?.Password);
        _recordingPreview = (_editorKey, converted.Script);
        UpdateScriptEditorState();
        Text("RecordState").Text = $"錄製完成：轉換 {converted.ConvertedCount} 條指令" +
            (converted.MaskedCount > 0 ? $"，已遮罩 {converted.MaskedCount} 個敏感值" : "") +
            (converted.UnconvertedCount > 0 ? $"，{converted.UnconvertedCount} 行未轉換（已保留為註解）" : "");
        Text("RunState").Text = "錄製預覽 · 尚未更動腳本";
        Box("OutputBox").Text =
            "原始 Playwright code（recording-stop 輸出，敏感值已遮罩）：\n" + PlaywrightCodeConverter.MaskSensitiveCode(code, knownCred?.Password) +
            "\n\n—— 錄製預覽（尚未套用）——\n" + converted.Script;
        Box("OutputBox").CaretIndex = 0;
        C<TabControl>("CaseToolTabs").SelectedIndex = 0;
        return true;
    }

    private async Task<bool> ApplyRecordingAsync(Func<Task<bool>>? confirm = null)
    {
        if (_recordingPreview is not { } preview || preview.Key != _editorKey ||
            _recording || _runCts is not null)
            return false;
        var current = ReadScriptEditor();
        if (!string.IsNullOrWhiteSpace(current.Content) &&
            !(confirm is not null ? await confirm() :
                await ConfirmAsync("套用錄製", "要以錄製結果取代目前編輯器內容嗎？已儲存的腳本不會改變。")))
            return false;
        if (_recordingPreview is not { } active || active != preview || _editorKey != preview.Key || ReadScriptEditor() != current ||
            _recording || _runCts is not null)
            return false;
        _recordingPreview = null;
        WriteScriptEditor(current with
        {
            Type = "cli",
            Name = string.IsNullOrWhiteSpace(current.Name) ? "錄製腳本" : current.Name,
            Content = preview.Script
        });
        Text("RecordState").Text = "已套用到草稿，尚未儲存";
        Text("RunState").Text = "錄製已套用到草稿 · 可加入驗證後試跑";
        Message("已套用錄製。請先檢閱步驟、補上網址驗證，再試跑。");
        Box("ExpectedUrlBox").Focus();
        return true;
    }

    private void SetRecordButtons(bool recording, bool busy)
    {
        _recording = recording;
        SetCaseInteractionBusy(recording || busy);
        Btn("StopRecordButton").IsEnabled = recording && !busy;
    }

    private void SetCaseInteractionBusy(bool busy)
    {
        foreach (var name in new[] { "CaseList", "SearchBox", "StatusFilter", "PriorityFilter",
                     "AddCaseButton", "SaveCaseButton", "DeleteCaseButton", "AddScriptButton",
                     "SaveScriptButton", "DeleteScriptButton", "ScriptCombo", "CaseSpaceCombo",
                     "CaseCredentialCombo", "NavSpacesButton", "NavBatchButton", "NavShareButton",
                     "NavAgentButton", "NavHistoryButton", "NavSettingsButton", "NavCaseManagerButton" })
            C<Control>(name).IsEnabled = !busy;
        Btn("RunButton").IsEnabled = !busy;
        Btn("StartRecordButton").IsEnabled = !busy;
        Box("RecordUrlBox").IsEnabled = !busy;
        UpdateScriptEditorState();
    }

    // ---------- settings ----------
    private void LoadSettings()
    {
        var s = _db.GetSettings();
        Box("CliPathBox").Text = s.PlaywrightCliPath;
        Box("BaseUrlBox").Text = s.BaseUrl;
        Box("WorkDirBox").Text = s.WorkingDirectory;
        Box("TimeoutBox").Text = s.TimeoutSeconds.ToString();
        Box("EnvBox").Text = s.EnvironmentVariables;
        Text("DbPathText").Text = _db.DbPath;
        UpdateCliDetect(s.PlaywrightCliPath);
        UpdateCaseTarget();
    }

    private void UpdateCliDetect(string configured)
    {
        var resolved = CliResolver.Resolve(configured);
        Text("CliDetectText").Text = resolved.Found
            ? $"✓ 已偵測到 playwright-cli：{resolved.Resolved}"
            : $"✗ 找不到 playwright-cli「{configured}」。請安裝：npm install -g @playwright/cli@latest（需 Node.js 20+），或填入完整路徑。";
    }

    public void SaveSettings()
    {
        int.TryParse(Box("TimeoutBox").Text, out var timeout);
        if (timeout <= 0) timeout = 60;
        _db.SaveSettings(new AppSettings(
            Box("CliPathBox").Text ?? "playwright-cli",
            Box("BaseUrlBox").Text ?? "",
            Box("WorkDirBox").Text ?? "",
            timeout,
            Box("EnvBox").Text ?? ""));
        LoadSettings();
        Message("設定已儲存到 SQLite。");
    }

    // ---------- import / export ----------
    public void ExportTo(string path) => File.WriteAllText(path, _db.ExportJson());
    public (int Cases, int Scripts) ImportFrom(string path) => _db.ImportJson(File.ReadAllText(path));

    private async Task ExportWithDialogAsync()
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "匯出案例與腳本",
            SuggestedFileName = "stagecase-export.json",
            FileTypeChoices = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } }
        });
        if (file is null) return;
        try { ExportTo(file.Path.LocalPath); Message($"已匯出到 {file.Path.LocalPath}"); }
        catch (Exception ex) { Message("匯出失敗：" + ex.Message); }
    }

    private async Task ImportWithDialogAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "匯入案例與腳本",
            AllowMultiple = false,
            FileTypeFilter = new[] { new FilePickerFileType("JSON") { Patterns = new[] { "*.json" } } }
        });
        if (files.Count == 0) return;
        try
        {
            var (cases, scripts) = ImportFrom(files[0].Path.LocalPath);
            RefreshAll();
            Message($"匯入完成：新增 {cases} 個案例、{scripts} 個腳本（不覆蓋既有資料）。");
        }
        catch (Exception ex) { Message("匯入失敗：" + ex.Message); }
    }

    // ---------- confirm dialog ----------
    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new Window
        {
            Title = title,
            Width = 420,
            Height = 200,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            FontFamily = FontFamily,
            Background = Avalonia.Media.Brushes.White
        };
        var yes = new Button { Content = "確定刪除", Background = Avalonia.Media.Brushes.Firebrick, Foreground = Avalonia.Media.Brushes.White, Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(6) };
        var no = new Button { Content = "取消", Padding = new Thickness(16, 8), CornerRadius = new CornerRadius(6) };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20),
            Spacing = 16,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 14 },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 10,
                    Children = { no, yes }
                }
            }
        };
        return await dialog.ShowDialog<bool>(this);
    }

    // ---------- Spaces / 帳號組 ----------
    private void SpaceMessage(string msg) => Text("SpaceMessageText").Text = msg;

    public void RefreshSpaces(long? selectId = null)
    {
        var spaces = _db.QuerySpaces();
        _loading = true;
        Spaces.Clear();
        foreach (var sp in spaces) Spaces.Add(new SpaceVm(sp));
        var target = Spaces.FirstOrDefault(x => x.Id == selectId)
            ?? Spaces.FirstOrDefault(x => x.Id == _currentSpaceId)
            ?? Spaces.FirstOrDefault();
        List("SpaceList").SelectedItem = target;
        Combo("BatchSpaceCombo").ItemsSource = Spaces.ToList();
        Combo("BatchSpaceCombo").SelectedItem = Spaces.FirstOrDefault(x => x.Id == target?.Id);
        _loading = false;
        if (target?.Space is not null) LoadSpace(target.Space);
        else
        {
            _currentSpaceId = null;
            Box("SpaceNameBox").Text = ""; Box("SpaceDomainBox").Text = ""; Box("SpaceDescBox").Text = "";
            RefreshCredentials(null);
            RefreshBatchCases();
        }
        RefreshCaseSpaceCombos(
            (Combo("CaseSpaceCombo").SelectedItem as SpaceVm)?.Id,
            (Combo("CaseCredentialCombo").SelectedItem as CredentialVm)?.Id);
    }

    private void LoadSpace(SpaceItem space)
    {
        _currentSpaceId = space.Id;
        Box("SpaceNameBox").Text = space.Name;
        Box("SpaceDomainBox").Text = space.Domain;
        Box("SpaceDescBox").Text = space.Description;
        RefreshCredentials(space.Id);
        RefreshBatchCases();
    }

    public void NewSpace()
    {
        _currentSpaceId = null;
        _loading = true; List("SpaceList").SelectedItem = null; _loading = false;
        Box("SpaceNameBox").Text = "";
        Box("SpaceDomainBox").Text = "https://";
        Box("SpaceDescBox").Text = "";
        RefreshCredentials(null);
        RefreshBatchCases();
        SpaceMessage("填寫後按「儲存 Space」。");
    }

    public long? SaveSpace()
    {
        try
        {
            var input = new SpaceInput(Box("SpaceNameBox").Text ?? "", Box("SpaceDomainBox").Text, Box("SpaceDescBox").Text);
            long id;
            if (_currentSpaceId.HasValue)
            {
                if (!_db.UpdateSpace(_currentSpaceId.Value, input)) { SpaceMessage("找不到此 Space。"); return null; }
                id = _currentSpaceId.Value;
            }
            else id = _db.CreateSpace(input);
            RefreshSpaces(id);
            RefreshCases(_currentCaseId);
            SpaceMessage("Space 已儲存。");
            return id;
        }
        catch (Exception ex) { SpaceMessage("儲存 Space 失敗：" + ex.Message); return null; }
    }

    public async Task<bool> DeleteSpaceAsync(Func<Task<bool>>? confirm = null)
    {
        if (!_currentSpaceId.HasValue) { SpaceMessage("請先選取要刪除的 Space。"); return false; }
        var ok = confirm is not null ? await confirm()
            : await ConfirmAsync("刪除 Space",
                $"確定要刪除 Space「{Box("SpaceNameBox").Text}」嗎？\n其帳號密碼組會一併刪除；使用此 Space 的案例會保留，改為未指定 Space。此動作無法復原。");
        if (!ok) { SpaceMessage("已取消刪除。"); return false; }
        var deleted = _db.DeleteSpace(_currentSpaceId.Value);
        _currentSpaceId = null;
        RefreshSpaces();
        RefreshCases(_currentCaseId);
        SpaceMessage(deleted ? "Space 已刪除，案例已改為未指定 Space。" : "找不到此 Space。");
        return deleted;
    }

    private void RefreshCredentials(long? spaceId, long? selectId = null)
    {
        var list = spaceId.HasValue ? _db.QueryCredentials(spaceId.Value) : new List<SpaceCredential>();
        _loading = true;
        Credentials.Clear();
        foreach (var cr in list) Credentials.Add(new CredentialVm(cr));
        var target = Credentials.FirstOrDefault(x => x.Id == selectId) ?? Credentials.FirstOrDefault();
        List("CredentialList").SelectedItem = target;
        _loading = false;
        if (target?.Credential is not null) LoadCredential(target.Credential);
        else
        {
            _currentCredentialId = null;
            Box("CredentialLabelBox").Text = "";
            Box("CredentialUsernameBox").Text = "";
            Box("CredentialPasswordBox").Text = "";
        }
    }

    private void LoadCredential(SpaceCredential cred)
    {
        _currentCredentialId = cred.Id;
        Box("CredentialLabelBox").Text = cred.Label;
        Box("CredentialUsernameBox").Text = cred.Username;
        Box("CredentialPasswordBox").Text = cred.Password;
        C<CheckBox>("ShowCredentialPasswordCheck").IsChecked = false;
        Box("CredentialPasswordBox").PasswordChar = '•';
    }

    public void NewCredential()
    {
        if (!_currentSpaceId.HasValue)
        {
            var id = SaveSpace();
            if (!id.HasValue) { SpaceMessage("請先儲存 Space，再新增帳號組。"); return; }
        }
        _currentCredentialId = null;
        _loading = true; List("CredentialList").SelectedItem = null; _loading = false;
        Box("CredentialLabelBox").Text = "";
        Box("CredentialUsernameBox").Text = "";
        Box("CredentialPasswordBox").Text = "";
        SpaceMessage("填寫後按「儲存帳號組」。密碼會加密存入 SQLite。");
    }

    public long? SaveCredential()
    {
        try
        {
            if (!_currentSpaceId.HasValue)
            {
                var spaceId = SaveSpace();
                if (!spaceId.HasValue) return null;
            }
            var input = new SpaceCredentialInput(_currentSpaceId!.Value,
                Box("CredentialLabelBox").Text ?? "", Box("CredentialUsernameBox").Text, Box("CredentialPasswordBox").Text);
            long id;
            if (_currentCredentialId.HasValue)
            {
                if (!_db.UpdateCredential(_currentCredentialId.Value, input)) { SpaceMessage("找不到此帳號組。"); return null; }
                id = _currentCredentialId.Value;
            }
            else id = _db.CreateCredential(input);
            var keepSpace = _currentSpaceId;
            RefreshSpaces(keepSpace);
            RefreshCredentials(keepSpace, id);
            RefreshCases(_currentCaseId);
            SpaceMessage("帳號組已儲存（密碼加密儲存）。");
            return id;
        }
        catch (Exception ex) { SpaceMessage("儲存帳號組失敗：" + ex.Message); return null; }
    }

    public async Task<bool> DeleteCredentialAsync(Func<Task<bool>>? confirm = null)
    {
        if (!_currentCredentialId.HasValue) { SpaceMessage("請先選取要刪除的帳號組。"); return false; }
        var ok = confirm is not null ? await confirm()
            : await ConfirmAsync("刪除帳號組",
                $"確定要刪除帳號組「{Box("CredentialLabelBox").Text}」嗎？\n使用它的案例會改為不使用帳號組。此動作無法復原。");
        if (!ok) { SpaceMessage("已取消刪除。"); return false; }
        var deleted = _db.DeleteCredential(_currentCredentialId.Value);
        var keepSpace = _currentSpaceId;
        RefreshSpaces(keepSpace);
        RefreshCases(_currentCaseId);
        SpaceMessage(deleted ? "帳號組已刪除。" : "找不到此帳號組。");
        return deleted;
    }

    // 案例編輯的 Space/帳號組下拉
    private void RefreshCaseSpaceCombos(long? spaceId, long? credentialId)
    {
        _loading = true;
        var spaceItems = new List<SpaceVm> { new(null) };
        spaceItems.AddRange(_db.QuerySpaces().Select(s => new SpaceVm(s)));
        Combo("CaseSpaceCombo").ItemsSource = spaceItems;
        Combo("CaseSpaceCombo").SelectedItem = spaceItems.FirstOrDefault(x => x.Id == spaceId) ?? spaceItems[0];
        _loading = false;
        RefreshCaseCredentialCombo(credentialId);
        UpdateCaseTarget(resetRecordingUrl: true);
    }

    private void RefreshCaseCredentialCombo(long? credentialId)
    {
        var spaceId = (Combo("CaseSpaceCombo").SelectedItem as SpaceVm)?.Id;
        var items = new List<CredentialVm> { new(null) };
        if (spaceId.HasValue)
            items.AddRange(_db.QueryCredentials(spaceId.Value).Select(c => new CredentialVm(c)));
        _loading = true;
        Combo("CaseCredentialCombo").ItemsSource = items;
        // 切換 Space 後，不屬於新 Space 的帳號組自動清空
        Combo("CaseCredentialCombo").SelectedItem = items.FirstOrDefault(x => x.Id == credentialId) ?? items[0];
        _loading = false;
    }

    private void OnCaseSpaceChanged()
    {
        ClearTrialSecrets();
        RefreshCaseCredentialCombo(null);
        UpdateCaseTarget(resetRecordingUrl: true);
    }

    private void ClearTrialSecrets()
    {
        Box("PasswordBox").Text = "";
        Box("SecretBox").Text = "";
    }

    private void UpdateCaseTarget(bool resetRecordingUrl = false)
    {
        var space = (Combo("CaseSpaceCombo").SelectedItem as SpaceVm)?.Space;
        var credential = (Combo("CaseCredentialCombo").SelectedItem as CredentialVm)?.Credential;
        var fallback = _db.GetSettings().BaseUrl?.Trim() ?? "";
        var hasSpaceUrl = !string.IsNullOrWhiteSpace(space?.Domain);
        var domain = hasSpaceUrl ? space!.Domain.Trim() : fallback;
        var origin = Uri.TryCreate(domain, UriKind.Absolute, out var uri) && uri.Scheme is ("http" or "https")
            ? $"（{uri.GetComponents(UriComponents.SchemeAndServer, UriFormat.SafeUnescaped)}）"
            : "";
        Text("CaseTargetText").Text = $"測試環境：{space?.Name ?? "全域設定"}{origin} · 帳號組：{credential?.Label ?? "未選擇"}";
        Text("CaseDomainText").Text = string.IsNullOrWhiteSpace(domain)
            ? "沒有預設網址。請選擇測試環境、設定 Base URL 或直接輸入錄製網址。"
            : $"變數預設網址：{domain}" + (hasSpaceUrl ? "" : "（全域）") + "\n腳本寫死的網址不會隨環境變更。";
        if (resetRecordingUrl || string.IsNullOrWhiteSpace(Box("RecordUrlBox").Text))
            Box("RecordUrlBox").Text = domain;
    }

    private void InsertVariable(string variable)
    {
        var box = Box("ScriptBox");
        var text = box.Text ?? "";
        var caret = Math.Clamp(box.CaretIndex, 0, text.Length);
        box.Text = text[..caret] + variable + text[caret..];
        box.CaretIndex = caret + variable.Length;
        box.Focus();
    }

    // ---------- 批量測試 + PDF 報告 ----------
    public void RefreshBatchCases()
    {
        BatchCases.Clear();
        if (!_currentSpaceId.HasValue)
        {
            Text("BatchSummaryText").Text = "請先選擇或建立 Space。";
            return;
        }
        var status = ComboText("BatchStatusFilter");
        var priority = ComboText("BatchPriorityFilter");
        var tag = Box("BatchTagBox").Text?.Trim() ?? "";
        var cases = _db.QueryCases(null,
                status.StartsWith("全部") ? null : status,
                priority.StartsWith("全部") ? null : priority)
            .Where(c => c.SpaceId == _currentSpaceId.Value)
            .Where(c => tag.Length == 0 || c.Tags.Contains(tag, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Id)
            .ToList();
        foreach (var c in cases)
            BatchCases.Add(new BatchCaseVm(c, _db.QueryScripts(null, c.Id).Count, CaseVariables.CredentialLabel(_db, c)));
        foreach (var vm in BatchCases)
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BatchCaseVm.IsSelected)) UpdateBatchSummary(); };
        UpdateBatchSummary();
    }

    private void UpdateBatchSummary()
    {
        var selected = BatchCases.Where(x => x.IsSelected).ToList();
        Text("BatchSummaryText").Text =
            $"已勾選 {selected.Count} 個案例、共 {selected.Sum(x => x.ScriptCount)} 支腳本（依序執行全部腳本，任一失敗該案例記失敗）";
    }

    public async Task<BatchRun?> RunBatchAsync()
    {
        if (!_currentSpaceId.HasValue || _db.GetSpace(_currentSpaceId.Value) is not { } space)
        {
            SpaceMessage("請先選擇 Space 再批量測試。");
            return null;
        }
        var selected = BatchCases.Where(x => x.IsSelected).Select(x => x.Case).ToList();
        if (selected.Count == 0)
        {
            SpaceMessage("請至少勾選一個案例。");
            return null;
        }
        _batchCts = new CancellationTokenSource();
        Btn("RunBatchButton").IsEnabled = false;
        Btn("CancelBatchButton").IsEnabled = true;
        Text("BatchProgressText").Text = $"批量測試開始：{selected.Count} 個案例";
        try
        {
            var runner = new BatchRunner(_db);
            var batch = await runner.RunAsync(space, selected,
                p => Dispatcher.UIThread.Post(() =>
                    Text("BatchProgressText").Text =
                        $"進度 {p.CurrentCase}/{p.TotalCases}：{p.CaseTitle}（{p.Message}）　通過 {p.Passed} · 失敗 {p.Failed} · 待確認 {p.Pending} · 已取消 {p.Cancelled}"),
                _batchCts.Token, Box("PasswordBox").Text, Box("SecretBox").Text);
            _lastBatchId = batch.Id;
            Text("BatchProgressText").Text =
                $"批量測試{batch.Status}：共 {batch.TotalCases} 案例，通過 {batch.PassedCases}、失敗 {batch.FailedCases}、待確認 {batch.PendingCases}、已取消 {batch.CancelledCases}，耗時 {batch.DurationMs} ms";
            GenerateReport(batch);
            RefreshRuns();
            RefreshCases(_currentCaseId);
            return batch;
        }
        catch (Exception ex)
        {
            Text("BatchProgressText").Text = "批量測試錯誤：" + ex.Message;
            return null;
        }
        finally
        {
            Btn("RunBatchButton").IsEnabled = true;
            Btn("CancelBatchButton").IsEnabled = false;
            _batchCts.Dispose(); _batchCts = null;
        }
    }

    public string? GenerateReport(BatchRun batch)
    {
        try
        {
            var dir = PdfReportGenerator.DefaultReportsDirectory();
            var path = Path.Combine(dir, PdfReportGenerator.SuggestFileName(batch));
            PdfReportGenerator.Generate(_db, batch, path);
            _lastReportPath = path;
            Text("ReportPathText").Text = "PDF 報告：" + path;
            Btn("OpenReportButton").IsEnabled = true;
            return path;
        }
        catch (Exception ex)
        {
            Text("ReportPathText").Text = "PDF 報告產生失敗：" + ex.Message;
            return null;
        }
    }

    private void RegenerateReport()
    {
        var batch = _lastBatchId.HasValue ? _db.GetBatchRun(_lastBatchId.Value)
            : _db.LatestBatchRun(_currentSpaceId);
        if (batch is null)
        {
            SpaceMessage("尚無批量測試紀錄可產生報告，請先執行批量測試。");
            return;
        }
        _lastBatchId = batch.Id;
        if (GenerateReport(batch) is not null)
            SpaceMessage("PDF 報告已重新產生。");
    }

    private void OpenPath(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (OperatingSystem.IsWindows())
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS())
                System.Diagnostics.Process.Start("open", path);
            else
                System.Diagnostics.Process.Start("xdg-open", path);
        }
        catch (Exception ex) { SpaceMessage("開啟失敗：" + ex.Message); }
    }

    // ---------- 分享 / Git 同步 ----------
    private void SyncLog(string line)
    {
        var box = Box("SyncOutputBox");
        box.Text = (box.Text ?? "") + line + "\n";
        box.CaretIndex = (box.Text ?? "").Length;
    }
    private Action<string> SyncOutput => line => Dispatcher.UIThread.Post(() => SyncLog(line));

    private ImportConflictStrategy SelectedImportStrategy() => ComboText("ImportStrategyCombo") switch
    {
        "略過" => ImportConflictStrategy.Skip,
        "另存新案例" => ImportConflictStrategy.NewCopy,
        _ => ImportConflictStrategy.Overwrite
    };

    private void LoadGitSettings()
    {
        Box("GitUrlBox").Text = _db.GetSetting("gitRepoUrl");
        Box("GitLocalPathBox").Text = _db.GetSetting("gitLocalPath");
        Box("GitBranchBox").Text = _db.GetSetting("gitBranch", "main");
        Box("GitCommitTemplateBox").Text = _db.GetSetting("gitCommitTemplate", "chore: update StageCase test cases {date}");
        UpdateGitProvider();
    }

    private void UpdateGitProvider()
        => Text("GitProviderText").Text = "偵測：" + GitSync.DetectProvider(Box("GitUrlBox").Text ?? "");

    public void SaveGitSettings()
    {
        _db.SetSetting("gitRepoUrl", (Box("GitUrlBox").Text ?? "").Trim());
        _db.SetSetting("gitLocalPath", (Box("GitLocalPathBox").Text ?? "").Trim());
        _db.SetSetting("gitBranch", string.IsNullOrWhiteSpace(Box("GitBranchBox").Text) ? "main" : Box("GitBranchBox").Text!.Trim());
        _db.SetSetting("gitCommitTemplate", Box("GitCommitTemplateBox").Text ?? "");
        UpdateGitProvider();
        SyncLog("Git 設定已儲存（不含任何 token/密碼）。");
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });
        return folders.Count > 0 ? folders[0].Path.LocalPath : null;
    }

    private async Task ExportFolderWithDialogAsync()
    {
        var path = await PickFolderAsync("選擇匯出資料夾");
        if (path is null) return;
        try
        {
            var summary = CaseFileSync.ExportFolder(_db, path);
            SyncLog("匯出到資料夾完成：" + summary);
        }
        catch (Exception ex) { SyncLog("匯出失敗：" + ex.Message); }
    }

    private async Task ImportFolderWithDialogAsync()
    {
        var path = await PickFolderAsync("選擇匯入資料夾");
        if (path is null) return;
        try
        {
            var summary = CaseFileSync.ImportFolder(_db, path, SelectedImportStrategy());
            SyncLog("從資料夾匯入完成：" + summary);
            RefreshSpaces(); RefreshAll(_currentCaseId);
        }
        catch (Exception ex) { SyncLog("匯入失敗：" + ex.Message); }
    }

    private async Task GitCloneAsync()
    {
        SaveGitSettings();
        var url = Box("GitUrlBox").Text?.Trim() ?? "";
        var path = Box("GitLocalPathBox").Text?.Trim() ?? "";
        if (url.Length == 0 || path.Length == 0) { SyncLog("請先填 Repo URL 與本機 clone 路徑。"); return; }
        var result = await GitSync.CloneAsync(url, path, Box("GitBranchBox").Text ?? "main", SyncOutput);
        SyncLog(result.Success ? "Clone 完成。" : "Clone 失敗：" + (result.Error ?? result.Combined));
        if (result.Success) await GitStatusAsync();
    }

    private async Task GitStatusAsync()
    {
        var path = Box("GitLocalPathBox").Text?.Trim() ?? "";
        if (path.Length == 0) { SyncLog("請先填本機 clone 路徑。"); return; }
        var status = await GitSync.StatusAsync(path, SyncOutput);
        Text("GitStatusText").Text = status.Detail +
            (status.ChangedFiles.Count > 0 ? "\n變更：" + string.Join(", ", status.ChangedFiles.Take(20)) : "");
    }

    private async Task GitPullAsync()
    {
        SaveGitSettings();
        var path = Box("GitLocalPathBox").Text?.Trim() ?? "";
        if (path.Length == 0) { SyncLog("請先填本機 clone 路徑。"); return; }
        var result = await GitSync.PullAsync(path, Box("GitBranchBox").Text ?? "main", SyncOutput);
        if (!result.Success)
        {
            SyncLog("Pull 失敗：" + (result.Error ?? result.Combined));
            return;
        }
        var summary = CaseFileSync.ImportFolder(_db, path, SelectedImportStrategy());
        SyncLog("Pull 完成並匯入：" + summary);
        RefreshSpaces(); RefreshAll(_currentCaseId);
        await GitStatusAsync();
    }

    private async Task GitPushAsync()
    {
        SaveGitSettings();
        var path = Box("GitLocalPathBox").Text?.Trim() ?? "";
        if (path.Length == 0) { SyncLog("請先填本機 clone 路徑。"); return; }
        var result = await GitSync.PushAsync(_db, path, Box("GitBranchBox").Text ?? "main",
            Box("GitCommitTemplateBox").Text ?? "",
            async files =>
            {
                SyncLog("將 commit 以下檔案：\n" + string.Join("\n", files));
                return await ConfirmAsync("確認 Push",
                    $"將 commit 並 push 以下 {files.Count} 個檔案到 {GitSync.DetectProvider(Box("GitUrlBox").Text ?? "")}：\n" +
                    string.Join("\n", files.Take(20)) + (files.Count > 20 ? $"\n…等 {files.Count} 個檔案" : ""));
            },
            SyncOutput);
        SyncLog(result.Success ? "Push 完成。" : "Push 未完成：" + (result.Error ?? result.Combined));
        await GitStatusAsync();
    }



    // 視窗/工作列圖示 + 頂部品牌圖示（內嵌資源不存在時保留文字標誌，不崩潰）
    private void LoadAppIcon()
    {
        try
        {
            var asm = typeof(MainWindow).Assembly;
            using var stream = asm.GetManifestResourceStream("StageCase.Gui.Assets.stagecase-256.png");
            if (stream is null) return;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            ms.Position = 0;
            Icon = new Avalonia.Controls.WindowIcon(ms);
            ms.Position = 0;
            var image = C<Image>("BrandIcon");
            image.Source = new Avalonia.Media.Imaging.Bitmap(ms);
            image.IsVisible = true;
            C<Border>("BrandFallback").IsVisible = false;
        }
        catch { /* 圖示載入失敗不影響功能 */ }
    }

    // ---------- 導覽（畫面切換，主區無整頁捲軸） ----------
    private static readonly string[] PageNames =
        { "PageCase", "PageSpaces", "PageBatch", "PageShare", "PageAgent", "PageHistory", "PageSettings", "PageCaseManager" };
    private static readonly string[] NavNames =
        { "NavCaseButton", "NavSpacesButton", "NavBatchButton", "NavShareButton", "NavAgentButton", "NavHistoryButton", "NavSettingsButton", "NavCaseManagerButton" };
    public int CurrentPage { get; private set; }

    public void ShowPage(int index)
    {
        CurrentPage = index;
        var managing = index == CaseManagerPage;
        C<Border>("QuickCaseSidebar").IsVisible = !managing;
        C<Grid>("WorkspaceGrid").ColumnDefinitions[0].Width = new GridLength(managing ? 0 : 308);
        if (managing) RefreshCaseManager();
        for (var i = 0; i < PageNames.Length; i++)
        {
            C<Grid>(PageNames[i]).IsVisible = i == index;
            var nav = Btn(NavNames[i]);
            nav.Classes.Remove("nav-selected");
            if (i == index) nav.Classes.Add("nav-selected");
        }
    }

    // ---------- Agent ----------
    private void InitAgentPage()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Combo("AgentCommandCombo").ItemsSource = new[] { "claude", "codex", "gemini" };
        Combo("AgentCommandCombo").Text = _db.GetSetting("agentCommand", "claude");
        Box("AgentWorkDirBox").Text = _db.GetSetting("agentWorkDir",
            Path.GetDirectoryName(Environment.ProcessPath ?? AppContext.BaseDirectory) ?? home);
        Combo("SkillTargetCombo").ItemsSource = new[]
        {
            Path.Combine(home, ".claude", "skills", "stagecase"),
            Path.Combine(Directory.GetCurrentDirectory(), ".claude", "skills", "stagecase"),
            Path.Combine(home, ".codex", "skills", "stagecase"),
        };
        Combo("SkillTargetCombo").SelectedIndex = 0;
        Btn("LaunchAgentButton").Click += (_, _) => LaunchAgent();
        Btn("PreviewPromptButton").Click += (_, _) =>
            Box("AgentPromptPreviewBox").Text = BuildAgentPrompt();
        Btn("InstallSkillButton").Click += (_, _) => InstallSkillFromUi();
        Btn("BrowseSkillTargetButton").Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "選擇 skill 安裝資料夾（會在其下建立 stagecase/SKILL.md）",
                AllowMultiple = false,
            });
            var folder = folders.FirstOrDefault()?.Path.LocalPath;
            if (!string.IsNullOrEmpty(folder))
                Combo("SkillTargetCombo").Text = Path.Combine(folder, "stagecase");
        };
    }

    private string CurrentSkillPath()
    {
        var target = Combo("SkillTargetCombo").Text?.Trim() ?? "";
        return target.Length == 0 ? "" : Path.Combine(target, "SKILL.md");
    }

    private string BuildAgentPrompt()
    {
        var space = _currentSpaceId.HasValue ? _db.GetSpace(_currentSpaceId.Value) : null;
        var task = Box("AgentTaskBox").Text?.Trim() ?? "";
        if (task.Length == 0) task = "請先用 StageCase CLI 查看目前的 Spaces 與測試案例，再依我的後續指示建置案例與腳本。";
        var exe = Environment.ProcessPath ?? "StageCase";
        return AgentLauncher.BuildPrompt(task, space?.Name,
            _currentCaseId.HasValue ? Text("DetailTitle").Text : null,
            CurrentSkillPath(), exe);
    }

    private void LaunchAgent()
    {
        var command = Combo("AgentCommandCombo").Text?.Trim() ?? "";
        var workDir = Box("AgentWorkDirBox").Text?.Trim() ?? "";
        if (command.Length == 0) { Text("AgentStatusText").Text = "請先填寫 agent 啟動指令（例如 claude）。"; return; }
        if (workDir.Length == 0) workDir = Directory.GetCurrentDirectory();
        _db.SetSetting("agentCommand", command);
        _db.SetSetting("agentWorkDir", workDir);
        try
        {
            var plan = AgentLauncher.BuildPlan(command, BuildAgentPrompt(), workDir);
            Box("AgentPromptPreviewBox").Text = BuildAgentPrompt() + "\n\n—— 啟動指令 ——\n" + plan.DisplayCommand;
            var (ok, message) = AgentLauncher.Launch(plan);
            Text("AgentStatusText").Text = message;
        }
        catch (Exception ex) { Text("AgentStatusText").Text = "開啟 Agent 失敗：" + ex.Message; }
    }

    private void InstallSkillFromUi()
    {
        var target = Combo("SkillTargetCombo").Text?.Trim() ?? "";
        if (target.Length == 0) { Text("SkillStatusText").Text = "請先選擇安裝目標資料夾。"; return; }
        try
        {
            var path = AgentLauncher.InstallSkill(target);
            Text("SkillStatusText").Text = "已安裝：" + path;
        }
        catch (Exception ex) { Text("SkillStatusText").Text = "安裝失敗：" + ex.Message; }
    }

    // ---------- automation (self-test / screenshot) ----------
    private async Task HandleAutomationArgsAsync()
    {
        var shot = Program.Args.FirstOrDefault(a => a.StartsWith("--screenshot="));
        var selfTest = Program.Args.Contains("--self-test");
        if (shot is null && !selfTest) return;
        await Task.Delay(900);

        var pass = true;
        var detail = "";
        if (selfTest)
        {
            (pass, detail) = await SelfTestAsync();
            var msg = $"SELF-TEST {(pass ? "PASS" : "FAIL")} {detail}";
            Console.WriteLine(msg);
            await File.WriteAllTextAsync(Path.Combine(Directory.GetCurrentDirectory(), "self-test-result.txt"), msg);
            if (shot is null) { Close(); Environment.Exit(pass ? 0 : 1); return; }
        }

        if (shot is not null)
        {
            var pageArg = Program.Args.FirstOrDefault(a => a.StartsWith("--screenshot-page="));
            if (pageArg is not null && int.TryParse(pageArg["--screenshot-page=".Length..], out var pageIndex))
                ShowPage(Math.Clamp(pageIndex, 0, PageNames.Length - 1));
            await Task.Delay(600);
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                var path = shot["--screenshot=".Length..];
                using var bitmap = new RenderTargetBitmap(new PixelSize((int)Bounds.Width, (int)Bounds.Height), new Vector(96, 96));
                bitmap.Render(this);
                bitmap.Save(path);
                Console.WriteLine($"SCREENSHOT SAVED {path}");
            });
            Close();
            Environment.Exit(pass ? 0 : 1);
        }
    }

    private async Task<(bool Pass, string Detail)> SelfTestAsync()
    {
        var checks = new List<(string Name, bool Ok)>();
        void Check(string name, bool ok) => checks.Add((name, ok));
        var stubArg = Program.Args.FirstOrDefault(a => a.StartsWith("--stub="));
        var stub = stubArg?["--stub=".Length..] ?? "playwright-cli";
        const string spaceSecret = "space-secret-123";

        try
        {
            Box("CliPathBox").Text = stub;
            Box("BaseUrlBox").Text = "https://fallback.test";
            Box("TimeoutBox").Text = "30";
            SaveSettings();
            Check("settings", _db.GetSettings().PlaywrightCliPath == stub);

            // Seed Space + 示範帳號
            var seedSpace = _db.QuerySpaces().FirstOrDefault(s => s.Name == "範例環境");
            var seedCred = seedSpace is null ? null : _db.QueryCredentials(seedSpace.Id).FirstOrDefault();
            Check("seedSpace", seedSpace is not null && seedCred?.Username == "demo@example.com" && seedCred.Password == "demo-password");

            // A new, unsaved case can be tried without creating a case or script row.
            var initialCases = _db.QueryCases().Count;
            var initialScripts = _db.QueryScripts().Count;
            NewCase();
            Box("CaseTitleBox").Text = "不儲存的試跑";
            NewScript();
            Box("ScriptBox").Text = "playwright-cli snapshot";
            var newTrial = await RunCurrentScriptAsync();
            Check("newCaseTrialDoesNotSave", newTrial?.Status == "待確認" && newTrial.TestCaseId is null &&
                _db.QueryCases().Count == initialCases && _db.QueryScripts().Count == initialScripts);

            NewCase();
            Check("newCaseDoesNotInheritOldDraft", string.IsNullOrEmpty(Box("ScriptBox").Text));

            // 建立 Space + 兩組帳號
            NewSpace();
            Box("SpaceNameBox").Text = "測試環境";
            Box("SpaceDomainBox").Text = "https://space.test";
            Box("SpaceDescBox").Text = "自我測試 Space";
            var spaceId = SaveSpace();
            NewCredential();
            Box("CredentialLabelBox").Text = "管理員";
            Box("CredentialUsernameBox").Text = "admin@space.test";
            Box("CredentialPasswordBox").Text = spaceSecret;
            var credId = SaveCredential();
            NewCredential();
            Box("CredentialLabelBox").Text = "一般使用者";
            Box("CredentialUsernameBox").Text = "user@space.test";
            Box("CredentialPasswordBox").Text = "user-secret-456";
            SaveCredential();
            Check("spaceCrud", spaceId.HasValue && credId.HasValue && _db.QueryCredentials(spaceId!.Value).Count == 2);

            // 案例選 Space/帳號組
            NewCase();
            Box("CaseTitleBox").Text = "自我測試登入案例";
            Box("CaseDescBox").Text = "GUI 自我測試建立";
            Box("CaseTagsBox").Text = "selftest,login";
            SetCombo("CasePriorityBox", "高");
            RefreshCaseSpaceCombos(spaceId, credId);
            var caseId = SaveCase();
            var savedCase = _db.QueryCases("自我測試登入").FirstOrDefault();
            Check("caseSpace", caseId.HasValue && savedCase is not null && savedCase.SpaceId == spaceId && savedCase.CredentialId == credId);

            // 切換 Space 清空不相容帳號組
            var otherSpaceId = _db.CreateSpace(new SpaceInput("其他環境", "https://other.test", ""));
            RefreshCaseSpaceCombos(spaceId, credId);
            var spaceItems = (Combo("CaseSpaceCombo").ItemsSource as IEnumerable<SpaceVm>)!.ToList();
            Combo("CaseSpaceCombo").SelectedItem = spaceItems.First(x => x.Id == otherSpaceId);
            Check("switchSpaceClearsCred", (Combo("CaseCredentialCombo").SelectedItem as CredentialVm)?.Id is null);
            RefreshCaseSpaceCombos(spaceId, credId);
            SaveCase();

            NewScript();
            Box("ScriptNameBox").Text = "自我測試腳本";
            Box("ScriptBox").Text = "playwright-cli open {{DOMAIN}}/login\nplaywright-cli fill \"getByLabel('Email')\" \"{{USERNAME}}\"\nplaywright-cli fill \"getByLabel('Password')\" \"{{PASSWORD}}\"\nplaywright-cli click \"getByRole('button', { name: 'Login' })\"\nassert-url {{DOMAIN}}/dashboard";
            var scriptId = SaveScript();
            Check("scriptCreate", scriptId.HasValue && _db.QueryScripts(null, caseId).Count == 1);

            Box("SearchBox").Text = "自我測試登入";
            Check("filter", Cases.Count == 1 && Cases[0].Title.Contains("自我測試"));
            Box("SearchBox").Text = "";
            RefreshCases(caseId);

            // Trial runs write history, not the saved script or case.
            var savedText = _db.GetScript(scriptId!.Value)!.Content;
            Box("ScriptBox").Text = savedText + "\n# 試跑草稿";
            LoadCase(_db.QueryCases().First(c => c.Id != caseId));
            LoadCase(_db.QueryCases().First(c => c.Id == caseId));
            Check("keepsDraftOnCaseSwitch", Box("ScriptBox").Text == savedText + "\n# 試跑草稿");
            Box("PasswordBox").Text = "";
            var okRun = await RunCurrentScriptAsync();
            var okDetail = okRun is null ? null : _db.GetRun(okRun.Id);
            Check("trialPreservesSavedScript", okDetail is not null && okDetail.ScriptId is null &&
                okDetail.TestCaseId == caseId && _db.QueryScripts(null, caseId).Count == 1 &&
                _db.GetScript(scriptId.Value)!.Content == savedText);
            Check("caseTargetVisible", Text("CaseTargetText").Text?.Contains("測試環境（https://space.test） · 帳號組：管理員") == true);
            Box("ExpectedUrlBox").Text = "not-a-url";
            var beforeValidation = Box("ScriptBox").Text;
            Check("badExpectedUrl", !AddUrlCheck() && Box("ScriptBox").Text == beforeValidation);
            Box("ScriptBox").Text = "playwright-cli open {{DOMAIN}}\nplaywright-cli close";
            Box("ExpectedUrlBox").Text = "https://space.test/dashboard";
            Check("urlCheckBeforeClose", AddUrlCheck() && Box("ScriptBox").Text ==
                "playwright-cli open {{DOMAIN}}\nassert-url \"https://space.test/dashboard\"\nplaywright-cli close");
            Check("spaceVarsRun", okRun?.Status == "通過"
                && okRun.Output.Contains("https://space.test/login")
                && okRun.Output.Contains("admin@space.test"));
            var dbBytes = File.ReadAllBytes(_db.DbPath);
            var walPath = _db.DbPath + "-wal";
            var walBytes = File.Exists(walPath) ? File.ReadAllBytes(walPath) : Array.Empty<byte>();
            Check("passwordEncrypted", okDetail is not null
                && !okDetail.Output.Contains(spaceSecret)
                && !System.Text.Encoding.UTF8.GetString(dbBytes).Contains(spaceSecret)
                && !System.Text.Encoding.UTF8.GetString(walBytes).Contains(spaceSecret));
            Check("history", okRun is not null && Runs.Any(r => r.Run.Id == okRun.Id));

            // 未選帳號組 + 腳本用密碼變數 -> 明確失敗
            NewCase();
            Box("CaseTitleBox").Text = "無帳號組案例";
            RefreshCaseSpaceCombos(null, null);
            var noCredCaseId = SaveCase();
            NewScript();
            Box("ScriptNameBox").Text = "需要密碼腳本";
            Box("ScriptBox").Text = "playwright-cli fill \"getByLabel('Password')\" \"{{PASSWORD}}\"";
            SaveScript();
            var missingRun = await RunCurrentScriptAsync();
            Check("missingPassword", missingRun?.Status == "失敗" && missingRun.Error.Contains("PASSWORD"));

            // 失敗腳本停止後續
            RefreshCases(caseId);
            NewScript();
            Box("ScriptNameBox").Text = "自我測試失敗腳本";
            Box("ScriptBox").Text = "playwright-cli open {{DOMAIN}}\nplaywright-cli failcmd\nplaywright-cli snapshot";
            SaveScript();
            var failRun = await RunCurrentScriptAsync();
            Check("runFailStops", failRun?.Status == "失敗" && (failRun.Steps?.Count ?? 0) == 2);

            // 錄製 stub：帳密值轉變數 + 遮罩（選 seed 帳號，stub 填 demo@example.com）
            RefreshCases(caseId);
            RefreshCaseSpaceCombos(seedSpace?.Id, seedCred?.Id);
            Box("RecordUrlBox").Text = "https://example.com/login";
            var started = await StartRecordingAsync();
            var previousDraft = Box("ScriptBox").Text;
            var stopped = started && await StopRecordingAsync();
            Check("recordingLeavesDraftUnchanged", stopped && _recordingPreview.HasValue &&
                Box("ScriptBox").Text == previousDraft);
            var declined = !await ApplyRecordingAsync(() => Task.FromResult(false));
            Check("decliningRecordingKeepsDraft", declined && Box("ScriptBox").Text == previousDraft);
            var applied = await ApplyRecordingAsync(() => Task.FromResult(true));
            var editor = Box("ScriptBox").Text ?? "";
            var output = Box("OutputBox").Text ?? "";
            Check("recordConvert", stopped && applied && editor.Contains("playwright-cli open")
                && editor.Contains("{{USERNAME}}") && editor.Contains("{{PASSWORD}}")
                && !editor.Contains("recorded-secret") && !output.Contains("recorded-secret"));
            RefreshCaseSpaceCombos(spaceId, credId);
            SaveCase();

            // 批量測試：3 案例（通過/失敗/待確認）
            var batchCaseIds = new List<long>();
            foreach (var (title, content) in new[]
            {
                ("批量通過案例", "playwright-cli open {{DOMAIN}}\nassert-url {{DOMAIN}}/dashboard"),
                ("批量失敗案例", "playwright-cli open {{DOMAIN}}\nplaywright-cli failcmd"),
                ("批量登入案例", "playwright-cli open {{DOMAIN}}/login\nplaywright-cli fill \"getByLabel('Password')\" \"{{PASSWORD}}\""),
            })
            {
                var cid = _db.CreateCase(new TestCaseInput(title, "批量自我測試", "中", "batch", "啟用", spaceId, credId));
                _db.CreateScript(new ScriptInput(cid, title + "腳本", "cli", content, "v1"));
                batchCaseIds.Add(cid);
            }
            RefreshSpaces(spaceId);
            RefreshBatchCases();
            foreach (var vm in BatchCases) vm.IsSelected = batchCaseIds.Contains(vm.Case.Id);
            UpdateBatchSummary();
            var batch = await RunBatchAsync();
            var batchItems = batch is null ? new List<BatchRunItem>() : _db.QueryBatchItems(batch.Id);
            Check("batchRun", batch is not null && batch.TotalCases == 3 && batch.PassedCases == 1
                && batch.FailedCases == 1 && batch.PendingCases == 1 && batchItems.Count == 3);
            Check("pdfReport", _lastReportPath is not null && File.Exists(_lastReportPath)
                && System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(_lastReportPath)[..4]) == "%PDF"
                && !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(_lastReportPath)).Contains(spaceSecret));

            // 批量取消：預先取消的 token，未執行案例標記已取消
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                var cancelBatch = await new BatchRunner(_db).RunAsync(_db.GetSpace(spaceId!.Value)!,
                    batchCaseIds.Select(id => _db.QueryCases().First(c => c.Id == id)).ToList(), null, cts.Token);
                Check("batchCancel", cancelBatch.CancelledCases == 3
                    && _db.QueryBatchItems(cancelBatch.Id).All(i => i.Result == "已取消"));
            }

            // 資料夾匯出/匯入 + 衝突策略 + 無密碼
            var exportDir = Path.Combine(Path.GetTempPath(), "stagecase-export-" + Guid.NewGuid().ToString("N"));
            CaseFileSync.ExportFolder(_db, exportDir);
            var exportedText = string.Join("\n", Directory.EnumerateFiles(exportDir, "*", SearchOption.AllDirectories)
                .Select(f => File.ReadAllText(f)));
            Check("folderExportNoPassword", !exportedText.Contains(spaceSecret) && exportedText.Contains("admin@space.test"));
            var skipSummary = CaseFileSync.ImportFolder(_db, exportDir, ImportConflictStrategy.Skip);
            var overwriteSummary = CaseFileSync.ImportFolder(_db, exportDir, ImportConflictStrategy.Overwrite);
            Check("importConflict", skipSummary.Skipped >= 1 && overwriteSummary.Updated >= 1);
            var freshDbPath = Path.Combine(Path.GetTempPath(), "stagecase-fresh-" + Guid.NewGuid().ToString("N"), "stagecase.db");
            var freshDb = new Db(freshDbPath);
            var freshSummary = CaseFileSync.ImportFolder(freshDb, exportDir, ImportConflictStrategy.Overwrite);
            Check("folderImportFresh", freshSummary.Added >= 3
                && freshDb.QuerySpaces().Any(s => s.Name == "測試環境")
                && freshDb.QueryCredentials(freshDb.QuerySpaces().First(s => s.Name == "測試環境").Id)
                    .All(c => c.Password == ""));

            // JSON 匯出無密碼 + 舊格式匯入
            var json = _db.ExportJson();
            var oldJson = "{\"testCases\":[{\"id\":99,\"title\":\"舊格式案例\",\"description\":\"\",\"priority\":\"中\",\"tags\":\"\",\"status\":\"啟用\",\"createdAt\":\"2026-01-01\",\"updatedAt\":\"2026-01-01\"}],\"scripts\":[]}";
            var (oldCases, _) = _db.ImportJson(oldJson);
            Check("jsonExportImport", !json.Contains(spaceSecret) && oldCases == 1
                && _db.QueryCases("舊格式案例").Count == 1);

            // Git provider 辨識
            Check("gitProvider",
                GitSync.DetectProvider("https://github.com/org/repo.git") == "GitHub"
                && GitSync.DetectProvider("https://gitlab.com/org/repo.git") == "GitLab"
                && GitSync.DetectProvider("git@gitlab.example.com:team/repo.git") == "GitLab"
                && GitSync.DetectProvider("git@git.example.com:team/repo.git") == "一般 Git");

            // 本機 bare repo 模擬共用遠端完整同步
            var gitRoot = Path.Combine(Path.GetTempPath(), "stagecase-git-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(gitRoot);
            var bare = Path.Combine(gitRoot, "remote.git");
            var clone1 = Path.Combine(gitRoot, "clone1");
            var clone2 = Path.Combine(gitRoot, "clone2");
            await GitSync.RunGitAsync(null, null, "init", "--bare", "-b", "main", bare);
            var cloneResult = await GitSync.CloneAsync(bare, clone1, "main", null);
            await GitSync.RunGitAsync(clone1, null, "config", "user.email", "test@example.com");
            await GitSync.RunGitAsync(clone1, null, "config", "user.name", "StageCase Test");
            var pushResult = await GitSync.PushAsync(_db, clone1, "main", "chore: sync {date}",
                _ => Task.FromResult(true), null);
            var clone2Result = await GitSync.CloneAsync(bare, clone2, "main", null);
            await GitSync.RunGitAsync(clone2, null, "config", "user.email", "test2@example.com");
            await GitSync.RunGitAsync(clone2, null, "config", "user.name", "StageCase Test 2");
            // 在 clone2 修改一個案例標題並 push
            var caseJsonPath = Directory.EnumerateFiles(Path.Combine(clone2, "cases"), "case.json", SearchOption.AllDirectories)
                .First(f => File.ReadAllText(f).Contains("批量通過案例"));
            File.WriteAllText(caseJsonPath, File.ReadAllText(caseJsonPath).Replace("批量通過案例", "批量通過案例（遠端修改）"));
            await GitSync.RunGitAsync(clone2, null, "add", "-A");
            await GitSync.RunGitAsync(clone2, null, "commit", "-m", "edit case title");
            var push2 = await GitSync.RunGitAsync(clone2, null, "push", "origin", "main");
            var pullResult = await GitSync.PullAsync(clone1, "main", null);
            var pullSummary = pullResult.Success
                ? CaseFileSync.ImportFolder(_db, clone1, ImportConflictStrategy.Overwrite)
                : new ImportSummary(0, 0, 0, 1, new());
            var repoText = string.Join("\n", Directory.EnumerateFiles(clone1, "*", SearchOption.AllDirectories)
                .Where(f => !f.Contains("/.git/")).Select(f => { try { return File.ReadAllText(f); } catch { return ""; } }));
            Check("gitSync", cloneResult.Success && pushResult.Success && clone2Result.Success
                && push2.Success && pullResult.Success && pullSummary.Updated >= 1
                && _db.QueryCases("遠端修改").Count == 1 && !repoText.Contains(spaceSecret));
            var badClone = await GitSync.CloneAsync("/nonexistent/remote.git",
                Path.Combine(gitRoot, "badclone"), "main", null);
            Check("gitError", !badClone.Success);

            // 刪除確認邏輯
            NewCase();
            Box("CaseTitleBox").Text = "待刪除案例";
            RefreshCaseSpaceCombos(null, null);
            var delId = SaveCase();
            var cancelled = await DeleteCaseAsync(() => Task.FromResult(false));
            var stillThere = delId.HasValue && _db.QueryCases("待刪除案例").Count == 1;
            var deleted = await DeleteCaseAsync(() => Task.FromResult(true));
            Check("deleteConfirm", !cancelled && stillThere && deleted && _db.QueryCases("待刪除案例").Count == 0);

            // Standalone manager: create/filter/move/open/rename/delete a group.
            ShowPage(CaseManagerPage);
            Box("ManagerGroupNameBox").Text = "驗收群組";
            SaveManagerGroup(renaming: false);
            var managerGroupId = SelectedManagerGroup?.Id;
            var choices = (IEnumerable<ManagerGroupChoice>)List("ManagerGroupList").ItemsSource!;
            List("ManagerGroupList").SelectedItem = choices.Single(g => g.IsAll);
            Box("ManagerSearchBox").Text = "自我測試登入案例";
            var rows = (IEnumerable<ManagerCaseRow>)List("ManagerCaseList").ItemsSource!;
            List("ManagerCaseList").SelectedItem = rows.Single(r => r.Case.Id == caseId);
            var destinations = (IEnumerable<ManagerGroupChoice>)Combo("ManagerTargetGroupCombo").ItemsSource!;
            Combo("ManagerTargetGroupCombo").SelectedItem = destinations.Single(g => g.Id == managerGroupId);
            var moved = MoveManagedCase();
            RefreshCaseManager(managerGroupId);
            rows = (IEnumerable<ManagerCaseRow>)List("ManagerCaseList").ItemsSource!;
            var inGroup = rows.Count() == 1 && rows.Single().Case.Id == caseId;
            List("ManagerCaseList").SelectedItem = rows.SingleOrDefault();
            OpenManagedCase();
            Check("managerMoveFilterOpen", moved && inGroup && CurrentPage == 0 && _currentCaseId == caseId);
            ShowPage(CaseManagerPage);
            Box("ManagerGroupNameBox").Text = "已更名的驗收群組";
            SaveManagerGroup(renaming: true);
            Check("managerRenameGroup", SelectedManagerGroup?.Name == "已更名的驗收群組");
            // Earlier import tests can re-create script rows. Snapshot the state immediately before deleting the group.
            var currentScripts = _db.QueryScripts(null, caseId).Select(s => s.Id).Order().ToArray();
            var cancelledDelete = !await RemoveManagerGroupAsync(() => Task.FromResult(false));
            Check("managerCancelGroupDelete", cancelledDelete && _db.QueryCaseGroupsByCase().TryGetValue(caseId!.Value, out var retainedGroup)
                && retainedGroup == managerGroupId);
            var deletedGroup = await RemoveManagerGroupAsync(() => Task.FromResult(true));
            Check("managerRemoveGroupPreservesCaseAndScripts", deletedGroup && !_db.QueryCaseGroupsByCase().ContainsKey(caseId.Value)
                && _db.QueryCases().Any(c => c.Id == caseId) && currentScripts.Length > 0
                && _db.QueryScripts(null, caseId).Select(s => s.Id).Order().SequenceEqual(currentScripts));

            // 導覽：頁面切換 + 案例點選直接開啟
            var navOk = true;
            for (var i = 0; i < PageNames.Length; i++) { ShowPage(i); navOk &= CurrentPage == i && C<Grid>(PageNames[i]).IsVisible; }
            ShowPage(0);
            Check("navigation", navOk);

            // 輸出黑框樣式：Classes 含 output（hover 不反白由樣式覆寫）
            Check("outputStyle", Box("OutputBox").Classes.Contains("output")
                && Box("SyncOutputBox").Classes.Contains("output")
                && Box("RunDetailBox").Classes.Contains("output"));

            // Agent：skill 內容、安裝、指令組裝跳脫（prompt 不進 shell）
            var skillDir = Path.Combine(Path.GetTempPath(), "stagecase-skill-" + Guid.NewGuid().ToString("N"));
            var skillPath = AgentLauncher.InstallSkill(skillDir);
            var evilPrompt = "任務 $(touch /tmp/pwned) `id` \"; rm -rf / #";
            var plan = AgentLauncher.BuildPlan("claude", evilPrompt, Path.GetTempPath());
            Check("agentSkill", File.Exists(skillPath)
                && File.ReadAllText(skillPath).Contains("stagecase")
                && AgentLauncher.SkillText.Contains("{{PASSWORD}}"));
            Check("agentLaunchPlan", !plan.DisplayCommand.Contains("pwned")
                && !plan.DisplayCommand.Contains("rm -rf")
                && File.Exists(plan.PromptFilePath)
                && File.ReadAllText(plan.PromptFilePath).Contains("pwned")
                && AgentLauncher.QuoteArgument("a'b") != "a'b");

            // CLI：case/script CRUD + --json + 不洩密碼（同進程呼叫，輸出導向暫存檔驗證邏輯改以 DB 驗證）
            var cliDbDir = Path.Combine(Path.GetTempPath(), "stagecase-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(cliDbDir);
            var cliDb = Path.Combine(cliDbDir, "stagecase.db");
            var cliAdd = StageCaseCli.Run(new[] { "case", "add", "--db", cliDb, "--title", "CLI 案例", "--space", "範例環境", "--json" });
            var cliCaseId = new Db(cliDb).QueryCases("CLI 案例").FirstOrDefault()?.Id ?? -1;
            var cliScript = StageCaseCli.Run(new[] { "script", "add", "--db", cliDb, "--case", cliCaseId.ToString(), "--name", "CLI 腳本",
                "--content", "open {{DOMAIN}}\nfill \"getByLabel('Password')\" \"{{PASSWORD}}\"", "--json" });
            var cliList = StageCaseCli.Run(new[] { "case", "list", "--db", cliDb, "--json" });
            var cliSpace = StageCaseCli.Run(new[] { "space", "list", "--db", cliDb, "--json" });
            var cliBad = StageCaseCli.Run(new[] { "case", "show", "99999", "--db", cliDb, "--json" });
            var cliDbCheck = new Db(cliDb);
            Check("cliCrud", cliAdd == 0 && cliScript == 0 && cliList == 0 && cliSpace == 0 && cliBad != 0
                && cliDbCheck.QueryCases("CLI 案例").Count == 1
                && cliDbCheck.QueryScripts(null, cliDbCheck.QueryCases("CLI 案例")[0].Id).Count == 1);

            // 截圖前：顯示批量測試頁與批量結果
            RefreshSpaces(spaceId);
            RefreshBatchCases();
            foreach (var vm in BatchCases) vm.IsSelected = batchCaseIds.Contains(vm.Case.Id);
            UpdateBatchSummary();
            if (batch is not null)
            {
                _lastBatchId = batch.Id;
                Text("BatchProgressText").Text =
                    $"批量測試{batch.Status}：共 {batch.TotalCases} 案例，通過 {batch.PassedCases}、失敗 {batch.FailedCases}、待確認 {batch.PendingCases}、已取消 {batch.CancelledCases}";
                if (_lastReportPath is not null) Text("ReportPathText").Text = "PDF 報告：" + _lastReportPath;
            }
            ShowPage(2);
        }
        catch (Exception ex)
        {
            checks.Add(("exception:" + ex.Message, false));
        }

        var pass = checks.All(c => c.Ok);
        return (pass, string.Join(" ", checks.Select(c => $"{c.Name}={(c.Ok ? "ok" : "NG")}")));
    }
}
