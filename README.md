<div align="center">

<img src="src/StageCase.Gui/Assets/icon.svg" alt="StageCase 圖示" width="96">

# 🎭 StageCase

### playwright-cli 測試案例管理系統

**錄製產生指令 · Spaces 帳號變數 · 批量測試 · PDF 報告 · 分享與同步 · Agent 整合**

以 **.NET 11 + Avalonia** 開發的桌面 GUI，結合
[playwright-cli](https://github.com/microsoft/playwright-cli) 做瀏覽器自動化測試。
單一執行檔交付，測試案例、腳本、Spaces 與執行紀錄全部存在本機 **SQLite**。

![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat-square)
![Avalonia](https://img.shields.io/badge/Avalonia-GUI-8B5CF6?style=flat-square)
![SQLite](https://img.shields.io/badge/SQLite-local-003B57?style=flat-square)
![playwright-cli](https://img.shields.io/badge/playwright--cli-recording-2EAD33?style=flat-square)
![Windows](https://img.shields.io/badge/Windows-x64-0078D6?style=flat-square)
![Linux](https://img.shields.io/badge/Linux-x64-FCC624?style=flat-square)

<img src="docs/assets/hero.png" alt="StageCase GUI：Spaces 與批量測試" width="100%">

</div>

## ✨ 功能亮點

| 功能 | 說明 |
| --- | --- |
| 📋 案例與腳本管理 | 案例 CRUD、搜尋與篩選；一案例多腳本，支援 playwright-cli 指令與 JavaScript run-code |
| 🌐 Spaces | 每個 Space 設定公用 Domain 與多組帳號密碼，案例選擇 Space 與帳號組 |
| 🔐 變數與密碼保護 | `{{DOMAIN}}`、`{{USERNAME}}`、`{{PASSWORD}}` 執行時才代入；密碼加密儲存、不出現在輸出與報告 |
| 🎬 錄製產生指令 | 在瀏覽器實際操作，自動轉換成 playwright-cli 指令，帳密自動變數化 |
| ▶️ 批量測試 | 勾選案例依序執行、進度顯示、可取消 |
| 📄 PDF 測試報告 | 制式版面：摘要、通過率圖表、案例總表、步驟明細，中文字型嵌入 |
| 🔁 案例分享 | JSON 與資料夾格式匯入/匯出，匯出永遠不含密碼 |
| 🐙 Git 同步 | 共用 git repository 同步案例，同時支援 GitHub 與 GitLab（含自架） |
| ✦ Agent 整合 | 內建 CLI 子命令 + skill，AI agent 可操控建置案例；GUI 可在終端機開啟 agent |
| 📦 單一 exe | self-contained single-file，目標機器不需安裝 .NET Runtime |

## 🎬 操作示範

### 案例管理與分群

在「案例管理」新增群組，將案例移至群組，再依群組篩選並開啟案例詳情。群組只儲存在本機，不會隨 Git 或 JSON 同步。

<img src="docs/assets/demo-case-management.gif" alt="在案例管理建立群組、移動案例並開啟詳情" width="100%">

### 錄製預覽、網址驗證與草稿試跑

在案例詳情開始錄製，停止後先預覽，再套用到草稿。新增網址驗證後可直接試跑，不會覆蓋已儲存的腳本。此 GIF 使用模擬 CLI 輸出示範操作流程。

<img src="docs/assets/demo-recording.gif" alt="在案例詳情預覽錄製結果、套用到草稿、加入網址驗證並試跑" width="100%">

### Space 批量測試與 PDF 報告

選擇測試環境與案例，依序執行並匯出 PDF。此 GIF 的案例結果來自模擬 CLI，PDF 則由 StageCase 實際產生。

<img src="docs/assets/demo-batch-report.gif" alt="選擇 Space 和測試案例、執行批量測試並檢視產出的 PDF" width="100%">

## 🚀 快速開始

### 1. 安裝 playwright-cli

需要 **Node.js 20+**：

```bash
npm install -g @playwright/cli@latest
playwright-cli --help
```

### 2. 執行 StageCase

Windows：解壓 `StageCase-win-x64.zip` 後雙擊 `StageCase.exe`。
首次啟動會自動在 exe 同目錄建立 `data/stagecase.db`，並建立範例 Space 與案例。

```powershell
.\StageCase.exe
```

> 若 Windows SmartScreen 跳出警告，是因為 exe 未做程式碼簽章；
> 點「其他資訊」→「仍要執行」即可。

沒有安裝 playwright-cli 也能管理案例；執行或錄製時程式會提示找不到，
並可在「設定」分頁改成 playwright-cli 的完整路徑。

### 案例管理與群組

從頂部的「案例管理」可依群組瀏覽、搜尋案例、移動案例或開啟詳情。每個案例可放在一個群組；刪除群組時保留案例及腳本，並將案例移回「未分群」。群組只保存在本機，不會改變案例的 Space，也不會隨 JSON 或 Git 匯出同步。

### 案例詳情：錄製、驗證、試跑

1. 在「案例與腳本」選取或新增案例。上方顯示目前選擇的測試環境與帳號組。
2. 按「錄製腳本」並確認起始網址。停止錄製後先檢閱預覽，再按「套用到草稿」。
3. 在 CLI 腳本填寫預期網址，按「新增網址驗證」。只有操作、沒有驗證時，結果為「待確認」。
4. 按「試跑（不儲存）」確認結果。試跑會留下執行紀錄，但不會新增或覆蓋案例與腳本；確定後再按「儲存腳本」。切換案例會保留未儲存的腳本草稿，關閉程式則不會保留。

### 3. 從原始碼建置

```bash
git clone https://github.com/pig-01/StageCase.git
cd StageCase
```

```bash
# Windows x64 單一 exe（self-contained）
dotnet publish src/StageCase.Gui -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o dist/win-x64
# 產出：dist/win-x64/StageCase.exe
```

```bash
# Linux x64 單一執行檔
dotnet publish src/StageCase.Gui -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o dist/linux-x64
```

需求：.NET 11 SDK（STS，支援至 2028-11-14）。安裝：

```bash
# Linux / macOS
curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 11.0
# Windows
winget install Microsoft.DotNet.SDK.11
```

字型檔不在 repo 內時，建置前先執行 `bash scripts/download-fonts.sh` 下載 Noto Sans TC。

## 🌐 Spaces：公用 Domain 與帳號密碼組

每個 Space 代表一個測試環境，設定公用 Domain 與多組帳號密碼
（例如「管理員」「一般使用者」）。案例選擇 Space 與帳號組後，
同一支腳本就能在不同環境、不同身分下執行：

```text
playwright-cli open {{DOMAIN}}/login
playwright-cli fill "getByLabel('Email')" "{{USERNAME}}"
playwright-cli fill "getByLabel('Password')" "{{PASSWORD}}"
playwright-cli click "getByRole('button', { name: 'Login' })"
playwright-cli snapshot
```

| 變數 | 來源 |
| --- | --- |
| `{{DOMAIN}}` | 案例所選 Space 的 Domain |
| `{{BASE_URL}}` | 同上（別名）；未選 Space 時用設定頁全域 Base URL |
| `{{USERNAME}}` | 案例所選帳號組的帳號 |
| `{{PASSWORD}}` | 案例所選帳號組的密碼（或工作階段變數） |
| `{{SECRET}}` | 工作階段變數（token / OTP，只存在記憶體） |

- 切換 Space 時，不屬於新 Space 的帳號組會自動清空。
- 刪除 Space：帳號組一併刪除，使用它的案例保留並改為未指定 Space。
- 腳本用了 `{{USERNAME}}` / `{{PASSWORD}}` 但未選帳號組時，執行前會明確提示。

### 測試結果與網址斷言

在命令型腳本中加入 `assert-url <完整網址>`，用目前頁面的網址驗證操作結果。例如登入後應進到儀表板：

```text
playwright-cli click "getByRole('button', { name: 'Login' })"
assert-url {{DOMAIN}}/dashboard
```

網址必須符合預期（含路徑、查詢參數與結尾斜線）。內部使用支援 `--raw eval` 的 playwright-cli。如果登入採非同步導頁，請先等待登入後的畫面就緒，再比對網址。網址斷言的實際值不會寫入執行紀錄。

- **通過**：腳本含已執行且通過的 `assert-url`，沒有失敗指令或未轉換的錄製步驟。
- **待確認**：指令順利執行，但沒有 StageCase 可辨識的斷言，或仍留有 `# [未轉換]`。任意 JavaScript 腳本成功執行也不會自動算驗證通過。
- **失敗**：指令或斷言失敗。批量報告會另外顯示待確認數量，不灌入通過數。

## 🎬 錄製產生指令

在案例頁的錄製區輸入起始 URL（預設帶入所選 Space 的 Domain）→
「開始錄製」開啟瀏覽器 → 實際操作 →「停止錄製」。
程式呼叫 playwright-cli 的錄製功能：

```bash
playwright-cli -s=stagecase-record open https://example.com/login --headed
playwright-cli -s=stagecase-record recording-start
# …在瀏覽器實際操作…
playwright-cli -s=stagecase-record recording-stop
playwright-cli -s=stagecase-record close
```

`recording-stop` 輸出的 Playwright code 會轉換成 playwright-cli 指令填入腳本編輯區；
錄到的帳號/密碼值轉成 `{{USERNAME}}` / `{{PASSWORD}}`，密碼欄自動遮罩，
無法轉換的行（如 `expect` 斷言）以註解保留。

## ▶️ 批量測試與 PDF 測試報告

在上方 Action 列的「批量測試」頁，選擇 Space（環境）並依狀態/優先級/標籤篩選、勾選案例後按「批量測試」：

- 依序執行（不並行，避免 playwright-cli session 互撞），顯示進度，可取消。
- 每個案例跑全部腳本；任一腳本失敗該案例記失敗，仍繼續下一個案例。
- 完成後自動產生制式 PDF 報告到 exe 同目錄 `reports/`，
  檔名如 `StageCase-<Space>-20261210-1130.pdf`。

報告版式固定：標題（Space、Domain、執行時間、總耗時）、摘要與通過率、
結果分佈長條圖、案例結果總表、案例明細（每步指令與結果、失敗錯誤節錄）、
頁尾頁碼。報告只顯示帳號組 label 與 username，**不含密碼明文**。
PDF 使用 PdfSharpCore（MIT），中文字型 Noto Sans TC（SIL OFL 1.1）嵌入，
在沒有中文字型的機器上開啟也不缺字。

## 🔁 案例分享：匯入 / 匯出

「分享與同步」頁提供兩種方式，**匯出永遠不含密碼明文**
（帳號組只匯出 label/username，匯入後各自填寫密碼）：

1. **單檔 JSON**：匯出/匯入全部案例、腳本、Spaces 與帳號組（相容舊格式）。
2. **資料夾格式**（git 友善、人可讀、diff 清楚）：

```text
spaces/<space-slug>/space.json         # 名稱、domain、說明、帳號組 label/username
cases/<case-slug>/case.json            # 標題、說明、優先級、標籤、狀態、所屬 space
cases/<case-slug>/scripts/<name>.pwcli # playwright-cli 指令序列
cases/<case-slug>/scripts/<name>.js    # run-code 腳本
README.md                              # 自動產生的格式說明
```

slug 首次匯出時產生並存回 DB，改標題不換路徑；匯入衝突可選
**覆蓋 / 略過 / 另存新案例**，完成後顯示新增/更新/略過/失敗摘要。覆蓋前先驗證該案例的腳本；缺檔或寫入失敗不會清掉原案例。

## 🐙 共用 Git Repository 同步（GitHub / GitLab）

團隊共用一個 git repository 記錄案例檔案，在「分享與同步」頁設定
repo URL、本機 clone 路徑與 branch，即可 Clone / Pull 並匯入 / 匯出並 Push / 查看狀態。
GitHub、GitLab（含自架）都支援，底層都是標準 git：

```bash
# GitHub
git clone https://github.com/<owner>/<repo>.git
# GitLab
git clone https://gitlab.com/<group>/<repo>.git
# SSH
git clone git@github.com:<owner>/<repo>.git
git clone git@gitlab.com:<group>/<repo>.git
```

- 認證交給 **git credential manager / SSH key**，App 不儲存 token 或密碼。
- Push 前要求本機同步庫乾淨且分支一致，先在暫存目錄預覽變更清單；取消不動工作樹或 Git 暫存區。保留既有 README，**不 force push**。
- merge conflict 時停止並顯示衝突檔案與處理指引，不自動亂解。

## ✦ Agent 整合：CLI + Skill + 終端機開啟

StageCase 同一支執行檔同時是 GUI 與命令列工具，AI agent
（Claude Code、Codex、Gemini 等）可直接操控本機 SQLite 建置測試案例：

```bash
StageCase --help                 # CLI 說明（Windows 用 StageCase.exe）
StageCase space list --json      # 列出 Spaces 與帳號組（不含密碼）
StageCase case list --space 測試環境 --json
StageCase case add --title "登入成功" --space 測試環境 --priority 高 --tags smoke,login --json
StageCase script add --case 3 --name "登入流程" --content "open {{DOMAIN}}/login
fill \"getByLabel('Email')\" \"{{USERNAME}}\"
fill \"getByLabel('Password')\" \"{{PASSWORD}}\"
click \"getByRole('button', { name: 'Login' })\"" --json
StageCase case show 3 --json     # 驗證案例與腳本
```

- 全部子命令：`space list/add/update/delete`、`case list/show/add/update/delete`、
  `script list/show/add/update/delete`、`skill path/install`，皆支援 `--json`。
- 資料庫與 GUI 相同（exe 旁 `data/stagecase.db`）；可用 `--db <路徑>` 指定。
- **永遠不輸出密碼**；腳本一律用 `{{DOMAIN}}` / `{{USERNAME}}` / `{{PASSWORD}}` 變數。

**Skill**：repo 內 [`skills/stagecase/SKILL.md`](skills/stagecase/SKILL.md)
教 agent CLI 用法與工作流程，也內嵌在 exe 裡。GUI 上方 Action 列的「Agent」頁可：

1. **安裝 Skill**：一鍵複製到 `~/.claude/skills/stagecase/`（或自選資料夾）。
2. **在終端機開啟 Agent**：選 `claude` / `codex` / `gemini` 或自訂指令、填任務描述，
   程式自動帶入 skill 路徑、CLI 用法與目前 Space/案例脈絡，在終端機啟動 agent。
   任務內容以暫存檔傳遞，不拼進 shell，避免注入。

```bash
# 也可以手動安裝 skill
StageCase skill install --target ~/.claude/skills/stagecase
```


## 🔐 資料與安全

- 資料庫預設在 exe 同目錄 **`data/stagecase.db`**（SQLite，WAL 模式）；
  目錄不可寫時改存 `%LOCALAPPDATA%\StageCase\data\stagecase.db`。
- 備份就是複製 `data` 資料夾（包含 `.stagecase-key` 金鑰檔）。
- 帳號密碼以 **AES-256-GCM 加密**存入 SQLite，不明文存放；
  隨機金鑰存放在資料目錄旁的 `.stagecase-key` 受限檔案。
  這是本機 at-rest 保護，**不是保險箱**：能同時讀取 DB 與金鑰檔的人仍可解密，
  請妥善保護資料目錄，不要把金鑰檔 commit 到 git。
- 密碼不出現在執行輸出、歷史紀錄、PDF 報告與匯出檔案中。
- 啟動參數 `--data-dir=<路徑>` 可指定資料庫目錄（或環境變數 `PTM_DATA_DIR`）。

## 🗂 專案結構

```text
StageCase/
├── README.md
├── docs/assets/              # README 截圖與操作 GIF
├── skills/stagecase/         # Agent skill（SKILL.md，內嵌於 exe）
├── src/StageCase.Gui/        # Avalonia GUI 正式版（StageCase.exe）
│   ├── MainWindow.axaml(.cs) # 主視窗：案例/Spaces 設定/批量/分享與同步/Agent/歷史/設定
│   ├── Cli.cs                # Agent CLI 子命令（space/case/script）
│   ├── AgentLauncher.cs      # 開啟終端機 agent + skill 安裝
│   ├── PdfReportGenerator.cs # 制式 PDF 報告（PdfSharpCore）
│   ├── ViewModels.cs
│   └── Fonts/                # Noto Sans TC（OFL）內嵌字型
└── src/StageCase/            # 共用層 + 網頁版 legacy
    ├── Db.cs                 # SQLite schema/migration/CRUD/匯入匯出
    ├── Runner.cs             # 執行引擎（變數代入、遮罩、取消）
    ├── BatchRunner.cs        # Space 批量測試
    ├── CaseFileSync.cs       # 資料夾案例格式匯入/匯出
    ├── GitSync.cs            # GitHub/GitLab 共用 git 同步
    ├── PlaywrightCodeConverter.cs  # 錄製 code 轉指令 + 遮罩
    ├── RecorderService.cs    # recording-start/stop
    ├── SecretProtector.cs    # AES-GCM 密碼加密
    ├── Models.cs
    └── Program.cs / Ui.cs    # 網頁版 legacy
```

網頁版（`src/StageCase/`）為先前的 ASP.NET Core 版本，保留為 legacy/選用，
與 GUI 版共用資料層與同一 SQLite schema，可互讀同一個 `data/stagecase.db`。

## ⚠️ 已知限制

- exe 未做程式碼簽章，Windows SmartScreen 可能出現警告。
- 批量與單一執行皆為依序執行；同時在其他終端使用同一 playwright-cli session 可能互相干擾。
- 錄製轉換支援常見動作（goto/click/fill/press/check/select 等）；
  複雜 JS 與 `expect` 斷言以註解保留，需手動調整。
- 密碼加密為本機保護而非保險箱；金鑰檔遺失需重新輸入密碼。
- Git 同步不自動解決 merge conflict，也不做 force push。
- 匯入不含密碼，匯入後需各自填寫。

## 🏷️ Release 發佈

GitHub Actions 會自動建置 Windows/Linux 單一執行檔並建立 Release：

- **手動發佈**：GitHub repo → Actions → Release → Run workflow，輸入版本（如 `v1.0.0`）後執行。
- **推 tag 觸發**：

```bash
git tag v1.0.0
git push origin v1.0.0
```

workflow 會安裝 .NET 11 SDK、下載 Noto Sans TC 字型、發佈 win-x64 與 linux-x64
self-contained single-file，打包 `StageCase-<版本>-win-x64.zip`、
`StageCase-<版本>-linux-x64.zip` 與 `SHA256SUMS.txt`，並以 `RELEASE_NOTES.md`
建立 GitHub Release。CI workflow 會在 push/PR 時建置兩個專案並跑 Linux 自我測試。
