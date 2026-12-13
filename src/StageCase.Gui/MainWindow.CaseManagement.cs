using Avalonia.Controls;

namespace StageCase.Gui;

public partial class MainWindow
{
    private const int CaseManagerPage = 7;
    private bool _refreshingManager;

    public sealed record ManagerGroupChoice(long? Id, string Name, int Count, bool IsAll = false)
    {
        public string Label => $"{Name}（{Count}）";
        public override string ToString() => Name;
    }

    public sealed record ManagerCaseRow(TestCase Case, long? GroupId, string GroupName, string Environment)
    {
        public string Meta => $"{GroupName} · {Case.Status} · 優先級 {Case.Priority} · {Case.ScriptCount} 支腳本 · {Environment}";
    }

    private void InitCaseManager()
    {
        Btn("NavCaseManagerButton").Click += (_, _) => ShowPage(CaseManagerPage);
        Btn("ManagerNewCaseButton").Click += async (_, _) =>
        {
            if (await NewCaseFromUiAsync()) ShowPage(0);
        };
        Btn("ManagerAddGroupButton").Click += (_, _) => SaveManagerGroup(renaming: false);
        Btn("ManagerRenameGroupButton").Click += (_, _) => SaveManagerGroup(renaming: true);
        Btn("ManagerDeleteGroupButton").Click += async (_, _) => await RemoveManagerGroupAsync();
        Btn("ManagerOpenCaseButton").Click += (_, _) => OpenManagedCase();
        Btn("ManagerMoveCaseButton").Click += (_, _) => MoveManagedCase();
        List("ManagerCaseList").DoubleTapped += (_, _) => OpenManagedCase();
        List("ManagerGroupList").SelectionChanged += (_, _) =>
        {
            if (_refreshingManager) return;
            UpdateManagerGroupEditor();
            RefreshManagedCases();
        };
        List("ManagerCaseList").SelectionChanged += (_, _) =>
        {
            if (!_refreshingManager) UpdateManagedCaseActions(syncDestination: true);
        };
        Combo("ManagerTargetGroupCombo").SelectionChanged += (_, _) =>
        {
            if (!_refreshingManager) UpdateManagedCaseActions(syncDestination: false);
        };
        Box("ManagerSearchBox").TextChanged += (_, _) =>
        {
            if (!_refreshingManager) RefreshManagedCases();
        };
    }

    private ManagerGroupChoice? SelectedManagerGroup => List("ManagerGroupList").SelectedItem as ManagerGroupChoice;
    private ManagerCaseRow? SelectedManagedCase => List("ManagerCaseList").SelectedItem as ManagerCaseRow;

    private void RefreshCaseManager(long? preferGroup = null)
    {
        var current = SelectedManagerGroup;
        var groups = _db.QueryCaseGroups();
        var total = _db.QueryCases().Count;
        var groupChoices = new List<ManagerGroupChoice>
        {
            new(null, "全部案例", total, true),
            new(null, "未分群", total - groups.Sum(g => g.CaseCount))
        };
        groupChoices.AddRange(groups.Select(g => new ManagerGroupChoice(g.Id, g.Name, g.CaseCount)));
        _refreshingManager = true;
        List("ManagerGroupList").ItemsSource = groupChoices;
        List("ManagerGroupList").SelectedItem = preferGroup.HasValue
            ? groupChoices.FirstOrDefault(g => g.Id == preferGroup) ?? groupChoices[0]
            : groupChoices.FirstOrDefault(g => current is not null && g.Id == current.Id && g.IsAll == current.IsAll) ?? groupChoices[0];
        Combo("ManagerTargetGroupCombo").ItemsSource = groupChoices.Skip(1).ToArray();
        _refreshingManager = false;
        UpdateManagerGroupEditor();
        RefreshManagedCases();
    }

    private void UpdateManagerGroupEditor()
    {
        var group = SelectedManagerGroup;
        Box("ManagerGroupNameBox").Text = group?.Id.HasValue == true ? group.Name : "";
        Btn("ManagerRenameGroupButton").IsEnabled = group?.Id.HasValue == true;
        Btn("ManagerDeleteGroupButton").IsEnabled = group?.Id.HasValue == true;
    }

    private void RefreshManagedCases()
    {
        var previous = SelectedManagedCase?.Case.Id;
        var current = SelectedManagerGroup;
        var locations = _db.QuerySpaces().ToDictionary(s => s.Id, s => s.Name);
        var groups = _db.QueryCaseGroups().ToDictionary(g => g.Id, g => g.Name);
        var memberships = _db.QueryCaseGroupsByCase();
        var rows = _db.QueryCases(Box("ManagerSearchBox").Text).Select(c =>
        {
            long? groupId = memberships.TryGetValue(c.Id, out var g) && groups.ContainsKey(g) ? g : null;
            return new ManagerCaseRow(c, groupId, groupId.HasValue ? groups[groupId.Value] : "未分群",
                c.SpaceId.HasValue ? locations.GetValueOrDefault(c.SpaceId.Value, "未指定環境") : "全域設定");
        }).Where(c => current is null || current.IsAll || c.GroupId == current.Id).ToList();

        _refreshingManager = true;
        List("ManagerCaseList").ItemsSource = rows;
        List("ManagerCaseList").SelectedItem = rows.FirstOrDefault(c => c.Case.Id == previous);
        _refreshingManager = false;
        Text("ManagerCountText").Text = rows.Count == 0
            ? "沒有符合的案例。可清除搜尋、切換群組或新增案例。"
            : $"共 {rows.Count} 個案例";
        UpdateManagedCaseActions(syncDestination: true);
    }

    private void UpdateManagedCaseActions(bool syncDestination)
    {
        var row = SelectedManagedCase;
        var combo = Combo("ManagerTargetGroupCombo");
        if (syncDestination)
        {
            _refreshingManager = true;
            combo.SelectedItem = row is not null && combo.ItemsSource is IEnumerable<ManagerGroupChoice> choices
                ? choices.FirstOrDefault(g => g.Id == row.GroupId) : null;
            _refreshingManager = false;
        }
        combo.IsEnabled = row is not null;
        Btn("ManagerOpenCaseButton").IsEnabled = row is not null;
        Btn("ManagerMoveCaseButton").IsEnabled = row is not null &&
            combo.SelectedItem is ManagerGroupChoice group && group.Id != row.GroupId;
    }

    private void SaveManagerGroup(bool renaming)
    {
        var id = renaming ? SelectedManagerGroup?.Id : null;
        if (renaming && id is null) return;
        try
        {
            var saved = _db.SaveCaseGroup(Box("ManagerGroupNameBox").Text ?? "", id);
            RefreshCaseManager(saved);
            Text("ManagerMessageText").Text = renaming ? "群組已重新命名。" : "群組已建立。可從「全部案例」選擇要移入的案例。";
        }
        catch (Exception ex)
        {
            Text("ManagerMessageText").Text = "無法儲存群組：" + ex.Message;
        }
    }

    private async Task<bool> RemoveManagerGroupAsync(Func<Task<bool>>? confirm = null)
    {
        if (SelectedManagerGroup is not { Id: long id } group) return false;
        if (!(confirm is not null ? await confirm() : await ConfirmAsync("刪除群組",
                $"刪除「{group.Name}」？只會移除群組，原本的案例與腳本會保留，並顯示為未分群。")))
            return false;
        try
        {
            var result = _db.DeleteCaseGroup(id);
            RefreshCaseManager();
            Text("ManagerMessageText").Text = result ? "群組已刪除，案例已回到未分群。" : "群組已不存在。";
            return result;
        }
        catch (Exception ex)
        {
            Text("ManagerMessageText").Text = "無法刪除群組：" + ex.Message;
            return false;
        }
    }

    private bool MoveManagedCase()
    {
        if (SelectedManagedCase is not { } row ||
            Combo("ManagerTargetGroupCombo").SelectedItem is not ManagerGroupChoice target ||
            target.Id == row.GroupId) return false;
        try
        {
            _db.SetCaseGroup(row.Case.Id, target.Id);
            RefreshCaseManager();
            Text("ManagerMessageText").Text = $"「{row.Case.Title}」已移到{target.Name}。";
            return true;
        }
        catch (Exception ex)
        {
            Text("ManagerMessageText").Text = "無法移動案例：" + ex.Message;
            return false;
        }
    }

    private void OpenManagedCase()
    {
        if (SelectedManagedCase is not { } row || _runCts is not null || _recording) return;
        _loading = true;
        List("CaseList").SelectedItem = Cases.FirstOrDefault(c => c.Id == row.Case.Id);
        _loading = false;
        LoadCase(row.Case);
        ShowPage(0);
    }
}
