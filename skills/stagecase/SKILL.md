---
name: stagecase
description: 使用 StageCase CLI 管理 playwright-cli 測試案例：查詢/建立 Space、測試案例與腳本（支援 --json），並依變數規則撰寫腳本。當使用者要求在 StageCase 建置測試案例、撰寫或修改測試腳本、查詢案例/Space 時使用。
---

# StageCase Skill

StageCase 是 playwright-cli 測試案例管理系統。同一支執行檔同時是 GUI 與 CLI：
以子命令（`space` / `case` / `script` / `skill`）啟動時進入 CLI 模式，
直接操作本機 SQLite 資料庫（與 GUI 共用同一份資料），不會開啟視窗。

執行檔名稱：Windows 為 `StageCase.exe`，Linux 為 `StageCase`。
以下範例以 `StageCase` 表示，請依實際路徑替換（例如 `"C:\Tools\StageCase\StageCase.exe"`）。

## 基本規則

- 加上 `--json` 取得乾淨 JSON（camelCase 欄位）供程式解析；不加則輸出繁體中文條列。
- 錯誤訊息寫在 stderr；exit code：`0` 成功、`1` 找不到資料/檔案、`2` 用法錯誤。
- **絕不輸出、也絕不寫入明文密碼。** CLI 只顯示帳號組的 label 與 username，
  密碼以加密形式存在資料庫，腳本中一律用 `{{PASSWORD}}` 變數代替。
- 資料庫位置：預設為執行檔同目錄 `data/stagecase.db`；可用 `--db <path>`、
  `--data-dir <dir>`（資料庫為 `<dir>/stagecase.db`）或環境變數 `STAGECASE_DB`
  覆寫。這些全域選項放在子命令之後，例如 `StageCase case list --db D:\data\stagecase.db --json`。

## 指令總覽

```bash
StageCase --help                 # 完整說明（agent --help 相同）
StageCase space list [--json]
StageCase space add --name <名稱> --domain <網域> [--description <說明>] [--json]
StageCase space update <id> [--name <名稱>] [--domain <網域>] [--description <說明>] [--json]
StageCase space delete <id> [--json]

StageCase case list [--space <名稱或id>] [--search <文字>] [--status 啟用|停用] [--priority 高|中|低] [--json]
StageCase case show <id> [--json]            # 含腳本清單
StageCase case add --title <標題> [--description <說明>] [--space <名稱或id>]
                   [--credential <label或id>] [--priority 高|中|低] [--tags <標籤>]
                   [--status 啟用|停用] [--json]
StageCase case update <id> [同 case add 欄位] [--no-space] [--no-credential] [--json]
StageCase case delete <id> [--json]

StageCase script list --case <案例id> [--json]
StageCase script show <id> [--json]          # 含腳本內容
StageCase script add --case <案例id> --name <名稱> [--type cli|run-code]
                     (--content "<內容>" | --file <路徑>) [--version-note <備註>] [--json]
StageCase script update <id> [--name <名稱>] [--type cli|run-code]
                        [--content "<內容>" | --file <路徑>] [--version-note <備註>] [--json]
StageCase script delete <id> [--json]

StageCase skill path [--json]                # 顯示預設安裝路徑（不寫檔）
StageCase skill install [--target <目錄>] [--json]   # 將本 SKILL.md 安裝到目錄
StageCase skill show                         # 印出內嵌 SKILL.md 全文
```

說明：

- Space 是「公用 Domain + 多組帳號密碼」的分組；案例選擇 Space 與帳號組後，
  腳本執行時 `{{DOMAIN}}` / `{{USERNAME}}` / `{{PASSWORD}}` 會被替換為實際值。
- `--space` 可填名稱或 id；`--credential` 可填帳號組 label 或 id。
  只填 `--credential` 未填 `--space` 時，若該帳號組在所有 Space 中唯一，會自動推定 Space。
- `case update` 只更新有提供的欄位；`--no-space` 清除 Space 與帳號組，
  `--no-credential` 只清除帳號組。`space update` / `script update` 同理只更新提供的欄位。
- 刪除 Space 時帳號組連帶刪除，案例保留並改為未指定 Space；刪除案例時其腳本保留（解除關聯）。
- 帳號組（帳號密碼）的新增/修改請在 GUI 的 Spaces 設定進行，CLI 不處理密碼。

## 範例

```bash
# 1. 先看有哪些 Space 與帳號組（不會顯示密碼）
StageCase space list --json

# 2. 建立案例並指定 Space / 帳號組
StageCase case add --title "登入流程" --description "驗證管理員可正常登入" \
  --space "正式站" --credential "管理員" --priority 高 --tags "login,smoke" --json

# 3. 把腳本寫成檔案再匯入（避免 shell 跳脫問題）
StageCase script add --case 3 --name "登入流程" --type cli --file login.txt \
  --version-note "初版" --json

# 4. 驗證案例與腳本
StageCase case show 3 --json
StageCase script show 5 --json
```

`--json` 輸出範例（`case add` / `case show`）：

```json
{
  "id": 3,
  "title": "登入流程",
  "description": "驗證管理員可正常登入",
  "priority": "高",
  "tags": "login,smoke",
  "status": "啟用",
  "spaceId": 1,
  "spaceName": "正式站",
  "credentialId": 2,
  "credentialLabel": "管理員",
  "credentialUsername": "admin@example.com",
  "scriptCount": 1,
  "createdAt": "2026-12-10 13:00:00",
  "updatedAt": "2026-12-10 13:00:00",
  "scripts": [
    { "id": 5, "testCaseId": 3, "name": "登入流程", "scriptType": "cli",
      "content": "open {{DOMAIN}}/login\n...", "versionNote": "初版" }
  ]
}
```

刪除成功回傳 `{"deleted": true, "id": 3}`；`skill install --json` 回傳 `{"path": "..."}`。

## playwright-cli 腳本格式

- 腳本類型 `cli`（預設）：**每行一條 playwright-cli 指令**，依序逐行執行；
  可寫或不寫 `playwright-cli` 前綴。`#` 開頭為註解，空行略過。
- 腳本類型 `run-code`：內容為 JavaScript（playwright-cli run-code 的程式碼）。
- 常用指令：`open <url>`、`goto <url>`、`click <ref或定位器>`、
  `fill <ref或定位器> <文字>`、`type <文字>`、`press <按鍵>`、
  `snapshot`（取得頁面結構與元素 ref）、`screenshot`、`wait-for`（等待）、
  `close`。定位器可用 `getByLabel('Email')`、`getByRole('button', { name: 'Login' })`
  等寫法，含空白或引號時以雙引號包覆整段定位器。

範例（登入流程）：

```text
# 登入流程：網域與帳密由 Space 變數帶入
open {{DOMAIN}}/login
snapshot
fill "getByLabel('Email')" "{{USERNAME}}"
fill "getByLabel('Password')" "{{PASSWORD}}"
click "getByRole('button', { name: 'Login' })"
snapshot
screenshot
close
```

## 變數規則（重要）

- `{{DOMAIN}}`：案例所選 Space 的 Domain。
- `{{USERNAME}}` / `{{PASSWORD}}`：案例所選帳號組的帳號與密碼，執行時才替換。
- **禁止**把明文密碼（或把 `{{PASSWORD}}` 換成實際密碼）寫進腳本、案例說明、
  檔案或回覆訊息；也不要嘗試從資料庫讀取密碼。
- 若案例未選 Space/帳號組，變數不會被替換，腳本應改用完整 URL 且不涉及登入，
  或先用 `case update` 補上 `--space` / `--credential`。

## 建議工作流程

1. `StageCase space list --json`：確認 Space 名稱、Domain 與可用帳號組 label。
2. `StageCase case list --json`（可加 `--search`）：避免重複建立相同案例。
3. `StageCase case add ... --json`：建立案例，記下回傳的 `id`。
4. 將腳本內容寫入暫存檔，用 `script add --case <id> --file <暫存檔> --json` 匯入
   （長內容不要用 `--content` 拼在 shell 字串裡，避免跳脫與注入問題）。
5. `StageCase case show <id> --json`：驗證案例欄位與腳本清單；
   需要檢查腳本全文時用 `script show <腳本id> --json`。
6. 回報建立/修改的案例 id、腳本 id 與內容摘要；不要回報任何密碼。

修改既有案例/腳本時，先 `case show` / `script show` 讀取現況，
再用 `update` 只改需要的欄位，改完再次 `show` 驗證。

## 常見錯誤

- exit code 2「缺少必填選項 --title」：補上必填欄位；用 `StageCase --help` 查用法。
- exit code 1「找不到 Space/案例/腳本」：先 `list --json` 確認 id 或名稱是否正確
  （名稱需完全一致；同名多筆時改用 id）。
- 「帳號組不屬於此 Space」：`--credential` 必須是該 `--space` 底下的帳號組，
  用 `space list --json` 查看每個 Space 的帳號組。
- `--priority` 只能是 `高` / `中` / `低`；`--status` 只能是 `啟用` / `停用`；
  `--type` 只能是 `cli` / `run-code`。
- `--content` 與 `--file` 只能擇一；`--file` 路徑不存在會回傳 exit code 1。
- 資料看起來是空的：可能連到不同資料庫，確認 `--db` / `--data-dir` /
  `STAGECASE_DB` 是否指向 GUI 使用的 `data/stagecase.db`。
- Windows 上從 PowerShell/cmd 執行 `StageCase.exe case list` 會直接在主控台輸出；
  若在 GUI 已開啟時操作 CLI，兩邊共用同一 SQLite，GUI 重新整理後即可看到變更。
