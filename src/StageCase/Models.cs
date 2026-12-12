namespace StageCase;

public sealed record CaseGroup(long Id, string Name, int CaseCount);

public record TestCase(long Id, string Title, string Description, string Priority, string Tags, string Status, string CreatedAt, string UpdatedAt, int ScriptCount = 0, long? SpaceId = null, long? CredentialId = null);
public record TestCaseInput(string Title, string? Description, string? Priority, string? Tags, string? Status, long? SpaceId = null, long? CredentialId = null);
public record ScriptItem(long Id, long? TestCaseId, string? TestCaseTitle, string Name, string ScriptType, string Content, string VersionNote, string CreatedAt, string UpdatedAt);
public record ScriptInput(long? TestCaseId, string Name, string? ScriptType, string Content, string? VersionNote);
public record RunStep(long Id, long RunId, int StepOrder, string Command, int? ExitCode, string Stdout, string Stderr, long DurationMs, string Status);
public record RunItem(long Id, long? ScriptId, string ScriptName, long? TestCaseId, string Status, string StartedAt, string? FinishedAt, long DurationMs, string Output, string Error, List<RunStep>? Steps = null);
public record AppSettings(string PlaywrightCliPath, string BaseUrl, string WorkingDirectory, int TimeoutSeconds, string EnvironmentVariables);

// Spaces：公用 Domain + 多組帳號密碼，腳本以 {{DOMAIN}}/{{USERNAME}}/{{PASSWORD}} 使用。
public record SpaceItem(long Id, string Name, string Domain, string Description, string CreatedAt, string UpdatedAt, int CredentialCount = 0);
public record SpaceInput(string Name, string? Domain, string? Description);
/// <summary>Password 為解密後的明文，只存在記憶體；SQLite 內為 AES-GCM 密文，匯出時不含密碼。</summary>
public record SpaceCredential(long Id, long SpaceId, string Label, string Username, string Password, string CreatedAt, string UpdatedAt);
public record SpaceCredentialInput(long SpaceId, string Label, string? Username, string? Password);

public record ExportData(string ExportedAt, List<TestCase> TestCases, List<ScriptItem> Scripts,
    List<SpaceItem>? Spaces = null, List<SpaceCredential>? Credentials = null);
public record ImportData(List<TestCase>? TestCases, List<ScriptItem>? Scripts,
    List<SpaceItem>? Spaces = null, List<SpaceCredential>? Credentials = null);

// 批量測試：一個 Space 內多案例依序執行，結果關聯既有 runs 歷史。
public record BatchRun(long Id, long? SpaceId, string SpaceName, string Domain, string StartedAt, string? FinishedAt,
    string Status, int TotalCases, int PassedCases, int FailedCases, int CancelledCases, long DurationMs)
{
    public int PendingCases => Status == "執行中" ? 0 : Math.Max(0, TotalCases - PassedCases - FailedCases - CancelledCases);
}
public record BatchRunItem(long Id, long BatchRunId, long? TestCaseId, string CaseTitle, string CredentialLabel,
    long? ScriptId, string ScriptName, long? RunId, string Result, long DurationMs, string Note);
public record BatchProgress(int CurrentCase, int TotalCases, string CaseTitle, int Passed, int Failed, int Cancelled, string Message, int Pending = 0);
