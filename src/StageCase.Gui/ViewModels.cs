using Avalonia.Media;

namespace StageCase.Gui;

public sealed class CaseVm
{
    public CaseVm(TestCase c) => Case = c;
    public TestCase Case { get; }
    public long Id => Case.Id;
    public string Title => Case.Title;
    public string Priority => Case.Priority;
    public string Status => Case.Status;
    public string Meta => $"{Case.Tags}  ·  腳本 {Case.ScriptCount}  ·  更新 {Case.UpdatedAt}";
    public IBrush PriorityBrush => Priority switch
    {
        "高" => new SolidColorBrush(Color.Parse("#FEE2E2")),
        "中" => new SolidColorBrush(Color.Parse("#FEF3C7")),
        _ => new SolidColorBrush(Color.Parse("#E0E7FF"))
    };
    public IBrush PriorityTextBrush => Priority switch
    {
        "高" => new SolidColorBrush(Color.Parse("#B91C1C")),
        "中" => new SolidColorBrush(Color.Parse("#92400E")),
        _ => new SolidColorBrush(Color.Parse("#3730A3"))
    };
    public IBrush StatusBrush => Status switch
    {
        "啟用" => new SolidColorBrush(Color.Parse("#DCFCE7")),
        "停用" => new SolidColorBrush(Color.Parse("#E5E7EB")),
        _ => new SolidColorBrush(Color.Parse("#FEF3C7"))
    };
}

public sealed class ScriptVm
{
    public ScriptVm(ScriptItem s) => Script = s;
    public ScriptItem Script { get; }
    public override string ToString() => $"{Script.Name}（{Script.ScriptType}）";
}

public sealed class RunVm
{
    public RunVm(RunItem r) => Run = r;
    public RunItem Run { get; }
    public string Title => $"#{Run.Id} {Run.ScriptName}";
    public string Meta => $"{Run.Status}  ·  {Run.StartedAt}  ·  {Run.DurationMs} ms";
    public IBrush StatusBrush => Run.Status switch
    {
        "通過" => new SolidColorBrush(Color.Parse("#DCFCE7")),
        "失敗" => new SolidColorBrush(Color.Parse("#FEE2E2")),
        _ => new SolidColorBrush(Color.Parse("#FEF3C7"))
    };
}

public sealed class SpaceVm
{
    public SpaceVm(SpaceItem? space) => Space = space;
    public SpaceItem? Space { get; }
    public long? Id => Space?.Id;
    public string Title => Space?.Name ?? "（未指定 Space）";
    public string Meta => Space is null ? "使用全域設定 Base URL" : $"{Space.Domain}  ·  帳號組 {Space.CredentialCount}";
    public override string ToString() => Space is null ? "（未指定 Space）" : $"{Space.Name} — {Space.Domain}";
}

public sealed class CredentialVm
{
    public CredentialVm(SpaceCredential? credential) => Credential = credential;
    public SpaceCredential? Credential { get; }
    public long? Id => Credential?.Id;
    public string Title => Credential?.Label ?? "（不使用帳號組）";
    public string Meta => Credential is null ? "" : $"{Credential.Username}  ·  密碼 ••••••••";
    public override string ToString() => Credential is null ? "（不使用帳號組）" : $"{Credential.Label}（{Credential.Username}）";
}

public sealed class BatchCaseVm : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected = true;
    public BatchCaseVm(TestCase c, int scriptCount, string credentialLabel)
    {
        Case = c; ScriptCount = scriptCount; CredentialLabel = credentialLabel;
    }
    public TestCase Case { get; }
    public int ScriptCount { get; }
    public string CredentialLabel { get; }
    public string Title => Case.Title;
    public string Meta => $"優先級 {Case.Priority} · {Case.Status} · 腳本 {ScriptCount} 支" +
        (CredentialLabel.Length > 0 ? $" · {CredentialLabel}" : "") +
        (Case.Tags.Length > 0 ? $" · {Case.Tags}" : "");
    public bool IsSelected
    {
        get => _isSelected;
        set { if (_isSelected != value) { _isSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsSelected))); } }
    }
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
