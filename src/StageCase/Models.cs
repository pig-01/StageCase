namespace StageCase;

public record TestCase(long Id, string Title, string Description, string Priority, string Tags, string Status, string CreatedAt, string UpdatedAt, int ScriptCount = 0);
public record TestCaseInput(string Title, string? Description, string? Priority, string? Tags, string? Status);
public record ScriptItem(long Id, long? TestCaseId, string? TestCaseTitle, string Name, string ScriptType, string Content, string VersionNote, string CreatedAt, string UpdatedAt);
public record ScriptInput(long? TestCaseId, string Name, string? ScriptType, string Content, string? VersionNote);
public record RunStep(long Id, long RunId, int StepOrder, string Command, int? ExitCode, string Stdout, string Stderr, long DurationMs, string Status);
public record RunItem(long Id, long? ScriptId, string ScriptName, long? TestCaseId, string Status, string StartedAt, string? FinishedAt, long DurationMs, string Output, string Error, List<RunStep>? Steps = null);
public record AppSettings(string PlaywrightCliPath, string BaseUrl, string WorkingDirectory, int TimeoutSeconds, string EnvironmentVariables);
public record ExportData(string ExportedAt, List<TestCase> TestCases, List<ScriptItem> Scripts);
public record ImportData(List<TestCase>? TestCases, List<ScriptItem>? Scripts);
