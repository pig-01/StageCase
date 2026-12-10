# StageCase — Playwright 測試案例管理系統

StageCase 是一個以 **ASP.NET Core (.NET 8)** 開發的桌面式本機應用程式，結合
[playwright-cli](https://github.com/microsoft/playwright-cli) 做瀏覽器自動化測試。
它以**單一執行檔**交付：Windows 上就是一個 `StageCase.exe`，不需要另外安裝 .NET Runtime，
也不需要架伺服器。測試案例、腳本、執行紀錄與設定全部存在本機 **SQLite** 資料庫。

## 快速開始（Windows）

1. 解壓 `StageCase-win-x64.zip`，得到 `StageCase.exe` 與本 README。
2. （建議）先安裝 playwright-cli，見下方「安裝 playwright-cli」。沒有安裝也能開啟 StageCase
   管理案例與腳本，只是執行腳本時會提示找不到 playwright-cli。
3. 雙擊 `StageCase.exe`。程式會：
   - 只綁定 `127.0.0.1`（不對外開放），優先使用 port `5080`，被占用時自動挑其他可用 port；
   - 自動開啟預設瀏覽器到管理介面；
   - 首次啟動自動在 exe 同目錄建立 `data/stagecase.db`，並建立一筆範例案例與範例腳本。
4. 要結束程式，關閉主控台視窗或在主控台按 `Ctrl+C`。

> 若 Windows SmartScreen 跳出「Windows 已保護您的電腦」，是因為 exe 未做程式碼簽章；
> 點「其他資訊」→「仍要執行」即可。部分防毒軟體對 self-contained single-file 程式首次
> 執行可能較慢（需解出原生函式庫到暫存目錄），屬正常現象。

### 啟動參數

| 參數 | 說明 |
| --- | --- |
| `--no-browser` | 不自動開啟瀏覽器（也可用環境變數 `PTM_NO_BROWSER=1`） |
| `--port 5090` | 指定 port（也可用環境變數 `PORT`） |
| 環境變數 `PTM_DATA_DIR` | 指定資料庫目錄（預設為 exe 同目錄的 `data/`） |

## 資料庫位置

- 預設：`StageCase.exe` 同目錄下的 **`data/stagecase.db`**（SQLite，WAL 模式）。
- 若 exe 目錄不可寫（例如放在 `C:\Program Files`），會自動改存到
  `%LOCALAPPDATA%\StageCase\data\stagecase.db`。
- 實際路徑可在介面「設定」頁或 `GET /api/health` 查看。
- 備份就是複製 `stagecase.db` 檔案；搬移到新電腦時把 exe 與 `data` 資料夾一起複製即可。

## 安裝 playwright-cli

playwright-cli 需要 **Node.js 20 或更新版本**。安裝方式（官方）：

```bash
npm install -g @playwright/cli@latest
playwright-cli --help
```

StageCase 預設呼叫 PATH 中的 `playwright-cli`。若你的安裝位置不在 PATH，或想指定特定版本，
到 StageCase 的「設定」頁把「playwright-cli 執行檔路徑 / 指令」改成完整路徑，例如：

```text
C:\Users\你的帳號\AppData\Roaming\npm\playwright-cli.cmd
```

設定頁也會顯示目前是否偵測得到 playwright-cli 及其解析到的路徑。

## 功能

- **儀表板**：案例數、腳本數、執行總次數、通過/失敗次數、最近執行列表；JSON 匯出/匯入。
- **測試案例**：新增/編輯/刪除，欄位包含標題、說明、優先級（高/中/低）、標籤、狀態
  （啟用/停用/草稿）、建立/更新時間；支援關鍵字搜尋與狀態/優先級篩選。
- **腳本**：新增/編輯/刪除，可關聯測試案例，含名稱、類型、內容、版本備註。
- **執行腳本**：逐行執行 playwright-cli 指令，每行記錄 stdout、stderr、exit code 與耗時；
  任一行失敗即停止後續指令，整體結果寫入執行歷史。
- **執行歷史**：列表與詳情（每一步指令與完整輸出）。
- **設定**：playwright-cli 路徑、Base URL、工作目錄、每條指令逾時秒數、環境變數。
- **健康檢查 API**：`GET /api/health` 回傳資料庫路徑與 playwright-cli 偵測結果。

## 腳本格式

### 類型一：playwright-cli 指令序列（預設）

每行一條指令，`#` 開頭為註解，空行略過。指令可寫或不寫 `playwright-cli` 前綴。
`{{BASE_URL}}` 會被換成設定頁的 Base URL（也會以環境變數 `BASE_URL` 傳入）。

```text
# 開啟網站並截圖
open {{BASE_URL}}
snapshot
type "Buy groceries" --submit
screenshot
close
```

常用指令（完整清單請執行 `playwright-cli --help`）：`open [url]`、`goto <url>`、`click <ref>`、
`type <text>`、`fill <ref> <text>`、`press <key>`、`snapshot`、`screenshot`、`close`。
其中 `<ref>` 是 `snapshot` 輸出中的元素編號（如 `e21`），所以通常先 `snapshot` 再操作元素。

### 類型二：JavaScript run-code

內容會以 `playwright-cli run-code "<內容>"` 執行，適合需要程式邏輯的情境：

```javascript
async page => {
  await page.goto('https://playwright.dev');
  await page.getByRole('link', { name: 'Get started' }).click();
}
```

### 執行行為說明

- 每條指令有逾時（設定頁，預設 60 秒），逾時會終止該程序並記為失敗。
- 截圖等產出檔案會落在設定頁的「工作目錄」（留空為程式啟動目錄）。
- 環境變數設定每行 `KEY=VALUE`，會傳入每個 playwright-cli 程序；
  例如 `PLAYWRIGHT_CLI_SESSION=my-session` 可固定使用同一個瀏覽器 session。

## 匯出 / 匯入

儀表板可匯出 JSON（全部案例＋腳本），也可匯入先前匯出的 JSON。
匯入一律以「新增」方式加入，不覆蓋既有資料，腳本與案例的關聯會自動對應到新編號。

## 從原始碼重新發佈單一 exe

需求：.NET 8 SDK。

```bash
# Windows x64 單一 exe（self-contained，不需目標機器安裝 .NET）
dotnet publish src/StageCase -c Release -r win-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o dist/win-x64
# 產出：dist/win-x64/StageCase.exe

# Linux x64 單一執行檔
dotnet publish src/StageCase -c Release -r linux-x64 --self-contained true \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true \
  -o dist/linux-x64
```

專案已在 `StageCase.csproj` 設定 `PublishSingleFile`、`SelfContained`、
`IncludeNativeLibrariesForSelfExtract`（SQLite 原生函式庫需能從單一檔案解出）與
single-file 壓縮，產出約 47 MB。

開發模式直接執行：

```bash
dotnet run --project src/StageCase -- --no-browser --port 5080
```

## 專案結構

```text
stagecase/
├── README.md
├── src/StageCase/
│   ├── StageCase.csproj   # 專案與 single-file 發佈設定
│   ├── Program.cs         # 啟動（port/瀏覽器/DB 路徑）與 REST API
│   ├── Db.cs              # SQLite 建表、WAL、seed、設定存取
│   ├── Runner.cs          # playwright-cli 逐行執行引擎
│   ├── Models.cs          # 資料模型
│   └── Ui.cs              # 內嵌繁體中文 UI（無外部 CDN 依賴）
├── dist/                  # 發佈產出（不進版控）
└── StageCase-win-x64.zip  # 交付壓縮檔（不進版控）
```

## 已知限制

- 執行腳本為同步執行：按下執行後需等全部指令跑完（或逾時）才顯示結果，尚無即時串流輸出。
- 同一時間若在多個瀏覽器分頁同時執行腳本，playwright-cli session 可能互相干擾；
  建議一次執行一個腳本，或以 `PLAYWRIGHT_CLI_SESSION` 區分 session。
- 介面只綁定 `127.0.0.1` 且無登入機制，設計為單人本機使用，請勿透過反向代理對外開放。
- exe 未做程式碼簽章，Windows SmartScreen 可能出現警告（見快速開始）。
- 匯入 JSON 不做去重，重複匯入會產生重複案例與腳本。
