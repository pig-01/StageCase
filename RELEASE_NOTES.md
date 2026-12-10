# StageCase v1.1.0

StageCase v1.1.0：導覽重構 + Agent 整合 + 專屬圖示 🎭
以 **.NET 11 + Avalonia** 開發的桌面 GUI，結合 playwright-cli 做瀏覽器自動化測試，
單一執行檔交付，案例、腳本、Spaces 與執行紀錄全部存在本機 SQLite。

## ✨ v1.1.0 更新

- 🧭 **導覽重構**：上方 Action 列美化（圖示＋文字、選中狀態）；「Spaces 設定」與「批量測試」
  拆為獨立頁面，「分享與同步」改名；左側點選案例直接開啟案例與腳本；
  移除左下角重複的匯入/匯出 JSON；主區改畫面切換/頁簽，不再整頁捲動
- ✦ **Agent 整合**：同一 exe 支援 CLI 子命令（`space/case/script/skill`，`--json` 輸出，
  不輸出密碼）；內建 skill 可一鍵安裝到 `~/.claude/skills/stagecase/`；
  GUI「Agent」頁可在終端機開啟 claude/codex/gemini 或自訂 agent 撰寫案例
- 🎨 **專屬圖示**：深藍舞台＋勾選清單＋播放鈕，工作列/標題列/左上角品牌區一致顯示
- 🖤 輸出黑框 hover 不再反白，維持深底淺字（文字選取反白保留）

## ✨ 亮點功能

- 📋 **案例與腳本管理**：案例 CRUD、搜尋與篩選；一案例多腳本，支援 playwright-cli 指令與 JavaScript run-code
- 🌐 **Spaces**：每個 Space 設定公用 Domain 與多組帳號密碼，案例選擇 Space 與帳號組，
  腳本以 `{{DOMAIN}}`、`{{USERNAME}}`、`{{PASSWORD}}` 變數執行；密碼 AES-256-GCM 加密儲存
- 🎬 **錄製產生指令**：在瀏覽器實際操作，自動轉換成 playwright-cli 指令，帳密自動變數化與遮罩
- ▶️ **批量測試**：依 Space 勾選案例依序執行、進度顯示、可取消
- 📄 **PDF 測試報告**：制式版面（摘要、通過率圖表、案例總表、步驟明細），中文字型嵌入，報告不含密碼
- 🔁 **案例分享與 Git 同步**：JSON 與資料夾格式匯入/匯出；共用 git repository 同步案例，
  同時支援 GitHub 與 GitLab（含自架），匯出永遠不含密碼

## 📦 下載

| 檔案 | 說明 |
| --- | --- |
| `StageCase-v1.1.0-win-x64.zip` | Windows x64：解壓後雙擊 `StageCase.exe` |
| `StageCase-v1.1.0-linux-x64.zip` | Linux x64：解壓後執行 `./StageCase` |
| `SHA256SUMS.txt` | 上述兩個 zip 的 SHA-256 校驗碼 |

self-contained single-file，目標機器不需安裝 .NET Runtime。

## 🚀 安裝與執行

執行/錄製腳本需要 playwright-cli（Node.js 20+）：

```bash
npm install -g @playwright/cli@latest
playwright-cli --help
```

Windows：

```powershell
Expand-Archive StageCase-v1.1.0-win-x64.zip
.\StageCase.exe
```

Linux：

```bash
unzip StageCase-v1.1.0-linux-x64.zip
chmod +x StageCase
./StageCase
```

首次啟動會自動在執行檔同目錄建立 `data/stagecase.db`，並建立範例 Space 與案例。

校驗下載檔案：

```bash
sha256sum -c SHA256SUMS.txt
```

## ⚠️ 已知限制

- exe 未做程式碼簽章，Windows SmartScreen 可能跳出警告（點「其他資訊」→「仍要執行」）。
- Windows 版以同程式碼的 Linux 版完整實測（25 項自我測試），Windows 實機操作歡迎回報問題。
- 密碼加密為本機 at-rest 保護、不是保險箱；金鑰遺失需重新填寫帳號密碼。
- Git 同步衝突不自動解決、不 force push；匯入案例不含密碼，需各自填寫。
