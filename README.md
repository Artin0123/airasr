# airasr

輕量級個人語音轉寫系統，結合 **Cloudflare Pages + Workers KV 網頁端** 與 **Windows 原生 WinForms 桌面客戶端**。透過單一雲端設定中心管理多組語音辨識供應商、OpenAI 相容文字潤飾與自訂詞彙表，兼顧瀏覽器長音檔轉寫與桌面端低延遲全域快捷鍵聽寫。

> 儲存庫：`https://github.com/Artin0123/airasr`

## 核心特色

- **雙端整合架構**：雲端採用 Cloudflare Pages Advanced Mode（Hono + Preact + Zod + Workers KV），桌面端採用 Windows 內建 `csc.exe` 編譯的單一執行檔 `airasr-client.exe`，零外部 SDK 或執行期相依。
- **多供應商轉寫與即時串流**：單次轉寫支援 `groq`、`google`、`mistral`；桌面端另支援 `google` Gemini Live WSS 即時串流聽寫，收到句級定稿即時逐段貼上，若連線尚未就緒前失敗則自動切回單次轉寫不中斷錄音。
- **GDI+ 懸浮膠囊與全域快捷鍵**：桌面端內建可拖曳、記憶座標、支援 Per-Monitor DPI 的懸浮膠囊（單次 `150×48`、即時 `360×82`、錯誤提示 `300×48`），搭配 Raw Input 全域切換快捷鍵（預設 `Right Ctrl`，嚴格區分左右鍵、固定 60 秒上限、`Esc` 取消）。
- **智慧貼上與容錯機制**：提供 `Ctrl+V`、`Ctrl+Shift+V`、`Shift+Insert` 三種寫入方式，貼上前自動偵測提權視窗（UIPI）並備份還原原剪貼簿；貼上失敗時保留文字於剪貼簿，並在 Win+V 剪貼簿歷程記錄只留最新一筆轉寫結果作為兜底；單次傳送失敗或取消亦將錄音保留於記憶體以支援一鍵重送。
- **瀏覽器端大檔靜音切塊**：網頁端對 `<= 12 MB` 常見格式（`.mp3` / `.wav` / `.m4a` / `.ogg` / `.flac`）直接原檔透傳；超過 12 MB 時由瀏覽器 Web Audio API 解碼為 16 kHz mono WAV，依每段 6 分鐘三段靜音窗自動找點切塊並即時追加結果。
- **統一深色繁體中文介面**：網頁與 WinForms 共用深色主題配色，且各端偏好開關存於本地（瀏覽器 `localStorage` / 桌面 `local_config.json`），零額外 KV 寫入消耗。

## 系統架構

```text
+-----------------------------------+          HTTPS (Bearer Token)          +-----------------------------------+
|      WinForms 本地桌面客戶端       | -------------------------------------> |    Cloudflare Pages Functions     |
|  - Raw Input 快捷鍵（切換 / 60s）  |  GET /api/settings (啟動/手動同步)     |  - Cookie / Bearer Token 驗證      |
|  - 可拖曳固定大小懸浮膠囊（GDI+）  | <------------------------------------- |  - 讀寫 Workers KV (單一設定檔)    |
|  - 貼上寫入（失敗保留剪貼簿）      |                                        |  - 代理網頁端轉寫與後處理請求      |
|  - 單一本地紀錄檔（保留最近 7 天） |                                        +-----------------+-----------------+
+-----------------+-----------------+                                                          |
                  |                                                                            |
                  | 直連 API（低延遲 + 支援即時 WSS）                                          | 讀寫 KV / 代理上游
                  v                                                                            v
+-----------------------------------+                                        +-----------------------------------+
|  groq / google / mistral / LLM    | <------------------------------------- |   Cloudflare Workers KV (1 Key)   |
|  - 單次：groq, google, mistral    |        網頁端單次轉寫 / 音檔轉寫        |  - Binding: SETTINGS_KV           |
|  - 即時：google (Gemini Live WSS) |        與後處理經 Pages Functions       |  - Key: "settings"                |
|  - 潤飾：openai 相容格式           |                                        +-----------------------------------+
+-----------------------------------+
```

## 支援的供應商與預設模型

### 單次與即時轉寫

| 供應商 | 模式 | 預設模型 | 詞彙參數 | 時間戳自動粒度 | 支援語言選項 | 備註 |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **groq** | 單次 | `whisper-large-v3` | `prompt`（逗號串接） | `word` + 規則分行 | 自動、中文 (`zh`)、英文 (`en`) | 指定語言對純語言音訊具強制辨識效果 |
| **google** | 單次 | `gemini-transcribe-1` | `custom_vocabulary`（陣列） | `word` + 規則分行 | 自動、台灣繁體 (`cmn-Hant-TW`)、簡體 (`cmn-Hans-CN`)、英文 (`en-US`) | 支援 `verbatim` / `smart` 風格；互斥優先序 `smart > 時間戳 > 詞彙` |
| **mistral** | 單次 | `voxtral-small-transcribe-3` | `context_bias`（多欄位） | `segment` | 自動、中文 (`zh`)、英文 (`en`) | 原生分句邊界準確 |
| **google** | 即時（桌面專用） | `gemini-transcribe-live-1` | `customVocabulary`（陣列） | 無 | 自動、台灣繁體 (`cmn-Hant-TW`)、簡體 (`cmn-Hans-CN`)、英文 (`en-US`) | WSS 直連，16 kHz mono PCM16 每 100 ms 送 3200 bytes |

### 文字潤飾（後處理）

- 採用 **OpenAI 相容格式**：設定 Base URL 後自動附加 `/chat/completions`，以 `Authorization: Bearer <key>` 驗證。
- 內建預設提示詞（可自訂並支援還原／清空／複製），單次逾時 20 秒或遇錯誤（含 HTTP 429）不重試，自動退回原始轉寫文字。

## 快速開始

### 1. 部署雲端後端與網頁端（Cloudflare Pages）

需求：Node.js 與 npm、Cloudflare 帳號。

```bash
git clone https://github.com/Artin0123/airasr.git
cd airasr
npm install
npm run build
```

於 Cloudflare Pages 專案控制台完成以下設定（本專案不依賴 `wrangler.toml`）：

1. **建置設定**：Build command 設為 `npm run build`，Build output directory 設為 `public`。
2. **綁定 Workers KV**：新增 KV Namespace Binding，變數名稱為 `SETTINGS_KV`。
3. **環境變數**：設定 `AUTH_TOKEN` 作為網頁登入與桌面客戶端連線密碼（此密鑰不會顯示於網頁介面）。

本地開發預覽：

```bash
npm run dev
```

### 2. 安裝 Windows 桌面客戶端

系統需求：**Windows 10 1809 或以上**（使用系統內建 `tar.exe` 與 `.NET Framework 4.x csc.exe`，免安裝 .NET SDK）。

#### 單行指令安裝／更新（PowerShell）

在任意資料夾執行以下指令，會自動下載原始碼並於目前目錄下的 `.\airasr\` 編譯出 `airasr-client.exe`；重複執行即可原地更新，並保留同目錄下的 `local_config.json`、`cloud_cache.json`、`clipboard_history.json` 與 `logs.jsonl`：

```powershell
irm https://raw.githubusercontent.com/Artin0123/airasr/master/client/build.ps1 | iex
```

#### 從本地儲存庫編譯

```powershell
.\client\build.ps1
```

編譯完成後產出位於 `client\dist\airasr-client.exe`。啟動後在「設定」分頁填入雲端網址與 `AUTH_TOKEN` 並點擊「立即同步」即可開始使用。

## 常用指令與測試

| 指令 | 說明 |
| :--- | :--- |
| `npm run build` | 透過 `esbuild` 同時建置 `public/_worker.js`、`public/dist/bundle.js` 與 `public/dist/login.js` |
| `npm run dev` | 啟動本地 `wrangler pages dev public --kv=SETTINGS_KV` 開發伺服器 |
| `npm run lint` | 使用 Biome 執行程式碼排版與靜態檢查 |
| `npm run check` | 依序執行 `biome check .`、`tsc --noEmit` 與 `node scripts/build.mjs` |
| `npm test` | 建置後以 `node --test` 執行後端與共用模組單元測試 |
| `npm run kv:export` | 將遠端 `SETTINGS_KV` 的 `settings` 匯出至 `settings-backup.json` |
| `npm run kv:import` | 將 `settings-backup.json` 匯入遠端 `SETTINGS_KV` |
| `.\client\test.ps1` | 編譯並執行桌面端 C# 單元測試（`client/tests/ClientTests.cs`），結束自動清理暫存檔 |

## API 端點總覽

除 `/api/health`、`/api/login`、`/api/logout` 外，其餘端點均須通過 `airasr_auth` `HttpOnly` Cookie 或 `Authorization: Bearer <AUTH_TOKEN>` 驗證；所有回應統一為 `{ ok: true, ... }` 或 `{ ok: false, code, message }`。

| 方法與路徑 | 用途 | KV 消耗 |
| :--- | :--- | :--- |
| `GET /api/health` | 健康檢查（免驗證） | 0 |
| `POST /api/login` | 驗證 `AUTH_TOKEN` 並簽發 30 天 SHA-256 衍生 `HttpOnly` Cookie | 0 |
| `POST /api/logout` | 清除登入 Cookie | 0 |
| `GET /api/settings` | 網頁與桌面客戶端讀取雲端設定 | 1 Read |
| `PUT /api/settings` | 儲存雲端設定（內容無變更時自動略過寫入） | 1 Read + 0~1 Write |
| `POST /api/transcribe` | 單次錄音／音檔轉寫代理（支援 `groq` / `google` / `mistral`） | 1 Read |
| `POST /api/polish` | OpenAI 相容文字潤飾代理（僅用於單次音訊轉寫） | 1 Read |

## 專案目錄結構

```text
airasr/
├── src/                  # Cloudflare Pages Worker 後端（Hono + Zod + KV）
│   ├── index.ts          # 路由、安全標頭、Cookie/Bearer 驗證與靜態資源轉發
│   ├── auth.ts           # SHA-256 衍生 HttpOnly Cookie 與 Bearer 驗證
│   ├── providers.ts      # groq / google / mistral 單次轉寫與 OpenAI 潤飾
│   ├── lines.ts          # word 時間戳規則分行演算法
│   ├── schemas.ts        # Zod 請求驗證結構
│   └── storage.ts        # SETTINGS_KV 讀寫與變更檢查
├── frontend/             # Preact + TypeScript 網頁前端
│   ├── main.tsx          # 主介面與單行導覽（轉寫 / 設定 / 登出）
│   ├── audio-wav.ts      # 16 kHz WAV 編碼、6 分鐘靜音切塊、5 秒麥克風測試
│   └── components/       # TranscribePage、SettingsPage、SecretInput、Select、TextToolbar
├── shared/               # 前後端共用型別（types.ts）與詞彙解析（vocab.ts）
├── public/               # 靜態資源（index.html、login.html、favicon.svg、css/style.css）
├── scripts/build.mjs     # esbuild 建置腳本
├── tests/                # 後端與共用工具單元測試（node --test）
├── client/               # Windows WinForms 本地客戶端（C# 5 / csc.exe）
│   ├── build.ps1         # 單行安裝與本地編譯腳本
│   ├── test.ps1          # 桌面端自動化單元測試腳本
│   ├── svg2ico.cs        # 將 public/favicon.svg 轉為內嵌圖示
│   ├── src/              # 膠囊渲染、音訊擷取、Raw Input 快捷鍵、貼上寫入、供應商與即時串流
│   └── tests/            # ClientTests.cs 桌面端測試
└── docs/                 # 架構計畫書（cf-winforms-plan.md）與供應商實測技術規格（provider-and-tech-notes.md）
```

## 技術文件

更多設計決策、各供應商實測行為（時間戳、語言代碼、互斥規則、Gemini Live 握手與收尾條件）及 WinForms GDI+ 膠囊渲染細節，請參閱：

- `docs/cf-winforms-plan.md` — 精簡架構計畫書與設計決策紀錄
- `docs/provider-and-tech-notes.md` — 供應商實測紀錄、演算法與桌面端技術規格
