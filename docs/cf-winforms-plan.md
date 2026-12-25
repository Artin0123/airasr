# airasr 精簡架構計畫書（Cloudflare Pages + KV + WinForms 本地客戶端）

> 各供應商實測行為、時間戳／語言／互斥細節、演算法參數與 Windows 桌面端技術規格另見 `docs/provider-and-tech-notes.md`。

## 1. 專案總覽與系統架構

本架構由兩個獨立子專案組成，統一採用深色主題與繁體中文介面（專有名詞如 `groq`、`google`、`mistral`、`openai` 保留英文）：

- **網頁與雲端後端（Cloudflare Pages Advanced Mode + Hono + Preact + TypeScript + Workers KV）**：以 `esbuild` 將 Hono 後端打包為單一 `public/_worker.js`、Preact 前端打包為 `public/dist/bundle.js`，前後端共用 `shared/types.ts`。單一 KV 儲存雲端設定，提供登入驗證（`HttpOnly` Cookie）、整合式「轉寫」頁（單次錄音＋5 秒麥克風回放測試＋音檔轉寫）與「設定」頁（轉寫來源、後處理來源、單框詞彙表，手動儲存）。KV 備份與還原透過 `npm run` 指令執行 `wrangler kv` 操作。
- **本地客戶端（`client/`，Windows WinForms，以系統內建 `csc.exe` 編譯）**：輕量本地聽寫工具，包含可拖曳且即時預覽框固定大小的懸浮膠囊、全域快捷鍵（固定切換觸發、固定 60 秒上限）、三種貼上寫入方式（失敗時結果留在剪貼簿）、聲音提示、以膠囊顯示的 5 秒試錄回放、單一份保留最近 7 天的本地紀錄與統計，以及自雲端同步設定。

### 1.1 目錄結構規劃

```text
package.json                    # dev / build / check / test / kv:export / kv:import
tsconfig.json                   # TypeScript strict + Preact JSX + workers-types
biome.json                      # Biome 排版與靜態檢查設定
shared/
  types.ts                      # 前後端共用型別（Settings、ApiResponse、Provider 等）
  vocab.ts                      # 詞彙表解析（一行一詞、去空白、去重）與共用工具
src/                            # Cloudflare Pages Worker 後端（Hono + Zod）
  index.ts                      # Hono 入口：安全標頭、Cookie/Bearer 驗證、API 路由、靜態資源轉發
  auth.ts                       # hono/cookie 簽發/清除 SHA-256 衍生 HttpOnly Cookie、Bearer 驗證
  schemas.ts                    # Zod 驗證 schema（login、settings、polish）
  storage.ts                    # SETTINGS_KV 讀寫（無變更略過寫入）
  providers.ts                  # groq / google / mistral 單次轉寫與 openai 格式潤飾
  lines.ts                      # word 時間戳規則分行演算法
frontend/                       # Preact + TSX 前端
  main.tsx                      # 應用入口與頂部單行導覽（轉寫 / 設定 + 右側登出）
  login.ts                      # 獨立登入頁互動腳本
  api.ts                        # fetch 封裝與型別化 API 呼叫
  audio-wav.ts                  # 16 kHz mono PCM16 WAV 編碼、6 分鐘靜音切塊、5 秒麥克風回放
  components/
    TranscribePage.tsx          # 整合轉寫頁（並排單次錄音＋5 秒測試＋音檔拖曳＋可編輯/還原結果框）
    SettingsPage.tsx            # 設定頁（轉寫來源、後處理來源、詞彙表、手動儲存與 2 秒冷卻）
    SecretInput.tsx             # 遮罩金鑰輸入與顯示切換元件
    Select.tsx                  # 統一深色下拉選單元件
    TextToolbar.tsx             # 還原／清空／複製圖示工具列元件
public/
  index.html                    # 主應用入口（由 _worker.js 驗證 Cookie，未登入 302 至 /login.html）
  login.html                    # 獨立登入頁（送出 POST /api/login 後跳轉 /）
  css/
    style.css                   # 深色設計變數與元件樣式
  dist/                         # esbuild 建置產物（bundle.js，gitignore）
  _worker.js                    # esbuild 建置產物（Hono Worker，gitignore）
scripts/
  build.mjs                     # 同時建置 public/_worker.js 與 public/dist/bundle.js
tests/                          # node --test 單元測試（lines、vocab、worker 路由與驗證）
client/                         # WinForms 本地客戶端（csc.exe / .NET Framework 4.x / C# 5）
  build.ps1                     # 以 svg2ico.cs 把 public\favicon.svg 轉成圖示，再用 csc.exe 編譯內嵌圖示的單一 exe
  test.ps1                      # 編譯並執行桌面端自動化單元測試，跑完自動清除暫存測試檔
  sound-preview.ps1             # 提示音試聽（-List 列出選項、編號播放、可自訂頻率與音色），換聲音前先在這裡試
  tests/
    ClientTests.cs              # 桌面端單元測試（x64 INPUT 大小、詞彙、遮罩、上游錯誤擷取與對應、取消／逾時、設定格式、快捷鍵與過時按鍵、貼上等待、WAV、音量比例、膠囊文字寬度與點擊判斷、紀錄格式與統計）
  src/
    Program.cs                  # 入口、單實例 Mutex（每個資料夾一個，不同資料夾的可同時執行）、Per-Monitor DPI、工作列視窗管理
    Models.cs                   # 本機設定、雲端設定快照、紀錄項目模型
    LocalStore.cs               # 本機設定（local_config.json）與雲端快取（cloud_cache.json）
    CloudClient.cs              # GET /api/settings 同步雲端設定
    Net.cs                      # 共用網路逾時（30 秒：雲端 20 秒不含上傳，客戶端含上傳，多留 10 秒）與 JSON 序列化設定
    Theme.cs                    # 設定視窗與膠囊共用配色
    AudioCapture.cs             # winmm.dll waveIn 16 kHz mono PCM16 擷取、WAV 封裝與 5 秒回放
    Providers.cs                # groq / google / mistral 單次轉寫 + LLM 文字潤飾
    GoogleLiveClient.cs         # ClientWebSocket 直連 google Gemini Live 即時轉寫
    HotkeyManager.cs            # Raw Input 全域快捷鍵（切換觸發、嚴格區分左右、組合規則與衝突偵測、殘留按鍵清理）與 Esc 取消
    PasteInjector.cs            # Ctrl+V / Ctrl+Shift+V / Shift+Insert、提權偵測與剪貼簿備份還原
    SoundCue.cs                 # 背景執行緒開始／結束提示音
    CapsuleForm.cs              # 可拖曳、固定大小 GDI+ UpdateLayeredWindow 懸浮膠囊（版型、文字、位置）
    CapsuleRenderer.cs          # 膠囊浮凸外框、內凹區、陰影與光暈的軟體合成（無鋸齒、結果快取）
    LogStore.cs                 # 單一本地紀錄檔（logs.jsonl），自動保留最近 7 天並計算統計
    SettingsForm.cs             # WinForms 2 分頁設定視窗（設定 / 紀錄）
    DictationController.cs      # 單次與即時聽寫狀態機、60 秒計時與背景串行貼上佇列
docs/
  cf-winforms-plan.md
  provider-and-tech-notes.md
```

### 1.2 系統資料流

```text
+-----------------------------------+          HTTPS (Bearer Token)          +-----------------------------------+
|      WinForms 本地客戶端          | -------------------------------------> |    Cloudflare Pages Functions     |
|  - Raw Input 快捷鍵（切換 / 60s） |  GET /api/settings (啟動/手動同步)     |  - 先驗證 Cookie / Bearer Token   |
|  - 可拖曳固定大小懸浮膠囊（GDI+） | <------------------------------------- |  - 讀寫 Workers KV (單一設定檔)   |
|  - 貼上寫入（失敗保留剪貼簿）     |                                        |  - 代理網頁端轉寫與後處理請求     |
|  - 單一本地紀錄檔（保留最近 7 天）|                                        +-----------------+-----------------+
+-----------------+-----------------+                                                          |
                  |                                                                            |
                  | 直連 API（低延遲 + 支援即時 WSS）                                          | 讀寫 KV / 代理上游
                  v                                                                            v
+-----------------------------------+                                        +-----------------------------------+
|  groq / google / mistral / LLM    | <------------------------------------- |   Cloudflare Workers KV (1 Key)   |
|  - 單次：groq, google, mistral    |        網頁端單次轉寫 / 音檔轉寫       |  - Key: "settings"                |
|  - 即時：google (Gemini Live WSS) |        與後處理經 Pages Functions      |    (來源、潤飾、詞彙設定 JSON)    |
|  - 潤飾：openai 相容格式          |                                        +-----------------------------------+
+-----------------------------------+
```

---

## 2. 決策分析紀錄

| 編號 | 決策項目               | 候選方案                                                                                                         | 最終決策                                     | 理由與影響分析                                                                                                                                                                                                                                                        |
| ---- | ---------------------- | ---------------------------------------------------------------------------------------------------------------- | -------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| D1   | Cloudflare 儲存層      | A. Workers KV<br>B. D1 SQLite                                                                                    | **A. Workers KV**                            | 雲端僅存單一設定 JSON（`settings`），寫入極低頻；KV 免建表免 SQL，搭配手動儲存與冷卻節流即可避開每秒 1 次寫入限制。                                                                                                                                                   |
| D2   | 驗證方式與防閃爍       | A. `localStorage` Token<br>B. 部署環境變數 `AUTH_TOKEN` + 網頁 `HttpOnly` Cookie + 客戶端 Bearer                 | **B. 單一 `AUTH_TOKEN` + Cookie / Bearer**   | 密碼存於部署環境變數，不在網頁顯示；網頁端登入後以 `SHA-256` 衍生值簽發 30 天 `HttpOnly` Cookie，透過 `_middleware.js` 檢查並於未登入時直接 302 導向 `/login.html` 避免閃爍，並提供「登出」清除 Cookie。客戶端以同密碼透過 Bearer Token 存取。                        |
| D3   | 設定儲存與無預設值     | A. 自動存檔＋預設設定<br>B. 手動儲存＋2 秒冷卻＋無變更不寫入＋無預設設定                                         | **B. 手動儲存＋防連點＋無預設設定**          | 透過快照比對（dirty-check）與 2 秒按鈕冷卻防止誤寫與連續寫入 KV；初次開啟全空，由使用者自行填寫或透過 `npm run kv:import` 匯入。                                                                                                                                      |
| D4   | KV 備份與還原          | A. 網頁匯入／匯出 UI<br>B. `npm run` 指令操作 `wrangler kv`                                                      | **B. `npm run` 指令保底**                    | 平常極少匯入／匯出，直接以 `npm run kv:export` 與 `npm run kv:import` 管理 KV，減少網頁介面與程式碼量。                                                                                                                                                               |
| D5   | 網頁端頁面精簡         | A. 5 頁（含獨立紀錄與統計頁）<br>B. 2 頁（轉寫 / 設定）                                                          | **B. 2 頁（轉寫 / 設定）**                   | 單次錄音與音檔轉寫合併於「轉寫」頁；詞彙表併入「設定」頁共用手動儲存按鈕；網頁端不設紀錄頁與統計頁，錯誤直接顯示於結果區。                                                                                                                                            |
| D6   | 來源與功能開關儲存位置 | A. 全部存入 KV<br>B. 網頁端來源與潤飾／詞彙／時間戳開關存瀏覽器 `localStorage`，客戶端存本地 `local_config.json` | **B. 偏好與開關各端本地儲存**                | 雲端 KV 僅存放設定頁管理的連線憑證、模型、語言、潤飾提示詞與詞彙表；網頁端來源選擇與功能開關存於瀏覽器 `localStorage`，客戶端存於 `local_config.json`，切換即時記住且消耗 0 次 KV 寫入。                                                                              |
| D7   | 時間戳粒度處理         | A. 介面提供 `segment`/`word` 下拉<br>B. 介面僅單一開關，後端自動套用各家最穩粒度                                 | **B. 介面單一開關＋後端自動選擇**            | 實測中 `mistral` 的 `segment` 邊界最準，`groq` 開詞彙時 `segment` 會合成 1 段須用 `word`，`google` 僅支援 `word`。後端自動對應（`mistral`→`segment`、`groq`/`google`→`word` 規則分行）最精簡且零踩雷。                                                                |
| D8   | 語言選單與輸出風格     | A. 全部移除<br>B. 保留語言下拉與 google 輸出風格                                                                 | **B. 皆保留**                                | `google` 須選 `cmn-Hant-TW` 才穩定輸出繁體中文，`groq`/`mistral` 保留自動／中文／英文選擇；`google` 的 `verbatim`/`smart` 輸出風格具實用價值。                                                                                                                        |
| D9   | 詞彙表設計             | A. 逐筆 CRUD＋詞彙後處理提示詞<br>B. 單一輸入框（逗號分隔，底層一行一詞）＋標籤管理                              | **B. 單框編輯＋標籤移除**                    | 自動去重並搭配手動儲存一次寫入 KV；僅供轉寫來源詞彙參數使用，不設獨立詞彙後處理提示詞框，啟用開關由各端本地控制。                                                                                                                                                     |
| D10  | 結果框編輯與還原       | A. 唯讀／編輯切換鈕<br>B. 預設可直接編輯＋「還原」按鈕                                                           | **B. 預設可編輯＋還原按鈕**                  | 減少操作步驟，隨時可微調並一鍵還原為原始轉寫輸出。                                                                                                                                                                                                                    |
| D11  | 連線測試端點           | A. 專屬測試 API 與 7 顆測試按鈕<br>B. 直接於實際轉寫／聽寫顯示錯誤                                               | **B. 誰調用就由誰顯示錯誤**                  | 避免維護額外測試音訊與握手探測邏輯；網頁轉寫錯誤直接顯示於結果區，客戶端（含即時模式）錯誤顯示於膠囊與本地紀錄。                                                                                                                                                      |
| D12  | 客戶端紀錄與統計       | A. 雲端同步歷史或純記憶體紀錄<br>B. 單一份本地紀錄檔，自動只保留最近 7 天                                        | **B. 本地單檔保留最近 7 天**                 | 啟動與寫入時自動清理超過 7 天的條目；統計標註「最近 7 天」（累計字數、時間、次數），介面永遠完整顯示全部內容，不設篩選、清除鈕與額外複製鈕。                                                                                                                          |
| D13  | 音訊格式與長音檔切塊   | A. 全面重編碼<br>B. 客戶端 16 kHz WAV（不存檔）；網頁小檔原檔透傳、大檔 6 分鐘 WAV 靜音切塊                      | **B. 客戶端 WAV + 網頁小檔透傳／大檔切塊**   | 客戶端單次上限 60 秒（WAV 約 1.92 MB，日常 5 秒約 160 KB），全程記憶體處理不寫入硬碟、零編碼延遲。網頁端音檔 `<= 12 MB` 的常見格式（`.mp3`/`.wav`/`.m4a`/`.ogg`/`.flac`）直接原檔透傳；超過才由瀏覽器 `Web Audio API` 解碼成 16 kHz WAV 並依 6 分鐘三段靜音窗切塊。   |
| D14  | 視覺主題與語系         | A. 深／淺色＋中／英文<br>B. 統一深色＋繁體中文（專有名詞用英文）                                                 | **B. 統一深色＋繁體中文**                    | 網頁與 WinForms 皆省去雙主題重繪與雙語字典維護成本。                                                                                                                                                                                                                  |
| D15  | 膠囊與寫入行為         | A. 固定位置／結束整段貼<br>B. 可拖曳並記憶座標、固定預覽框、三種貼上方式、即時句級定稿逐段貼                     | **B. 保留拖曳、固定預覽框與即時逐段貼**      | 單次 `150 × 48`（結束後整段一次貼）、即時固定 `360 × 82`（收到 `google` Live 句級定稿即逐段貼入）；貼上前偵測提權視窗（UIPI）或剪貼簿失敗時保留結果於剪貼簿，聽寫固定切換觸發與 60 秒上限。                                                                           |
| D16  | 網頁後端與建置工具鏈   | A. 散落 `functions/api/*.js` + 原生 DOM<br>B. Hono + Preact + TypeScript + Zod + esbuild + Biome（`_worker.js`） | **B. Hono + Preact + Zod + esbuild + Biome** | 單一 Hono 實例集中管理路由、Middleware、`hono/cookie` 與靜態資源轉發；Preact（~4 KB）與後端共用 `shared/types.ts`；`esbuild` 毫秒級同時打包前後端；`zod` 處理請求驗證；`@biomejs/biome` 統一排版與靜態檢查；測試採內建 `node --test`；`Env` 僅 3 個欄位直接手寫型別。 |

---

## 3. 資料結構設計

### 3.1 Cloudflare Workers KV 結構

- **Binding 名稱**：`SETTINGS_KV`
- **Key**：`"settings"`（讀取時若端點、模型或潤飾提示詞為空，於記憶體自動帶入官方預設值；API Key 一律留空由使用者填寫）

```json
{
  "updatedAt": 0,
  "sources": {
    "single": {
      "groq": {
        "endpoint": "",
        "key": "",
        "model": "",
        "lang": "auto"
      },
      "google": {
        "endpoint": "",
        "key": "",
        "model": "",
        "lang": "auto",
        "variant": "verbatim"
      },
      "mistral": {
        "endpoint": "",
        "key": "",
        "model": "",
        "lang": "auto"
      }
    },
    "realtime": {
      "google": {
        "endpoint": "",
        "key": "",
        "model": "",
        "lang": "auto"
      }
    }
  },
  "polish": {
    "endpoint": "",
    "key": "",
    "model": "",
    "prompt": ""
  },
  "vocab": {
    "text": ""
  }
}
```

- 網頁端「轉寫頁」的本地偏好（來源 `airasr_source`、詞彙表 `airasr_use_vocab`、文字潤飾 `airasr_use_polish`、時間戳開關 `airasr_file_timestamps`）皆存放於瀏覽器 `localStorage`，不寫入 KV。

### 3.2 本地客戶端檔案（與執行檔放在同一資料夾）

1. **`local_config.json`**：

   ```json
   {
     "cloudUrl": "",
     "authToken": "",
     "dictMode": "single",
     "hotkey": "Right Ctrl",
     "writeMethod": "ctrlv",
     "sound": true,
     "usePolish": false,
     "useVocab": false,
     "capsuleRelX": -1,
     "capsuleRelY": -1
   }
   ```
2. **`cloud_cache.json`**：最近一次自 `GET /api/settings` 同步的設定快照與 `syncedAt` 時間戳。
3. **`logs.jsonl`**：單一份本地紀錄檔（每行一筆 JSON，僅保留最近 7 天，超過 `now - 7 * 86400 * 1000` 自動修剪）：

   ```json
   {"timestamp":1730000000000,"type":"transcript","source":"groq","mode":"single","app":"Code.exe","duration":5.2,"elapsed":1.1,"chars":42,"summary":"groq 單次聽寫完成","detail":"轉寫完整內容","session":1730000000000,"resent":false}
   ```

   - `session`：同一次聽寫共用的編號（開始時間的 Unix 毫秒）；即時模式一次會寫多句，每句的 `duration` 只記與上一句之間的時長。`resent` 表示是重送保留錄音的結果。
   - 統計（「最近 7 天」）：加總 `type == "transcript"` 之 `chars`（累計字數）、`duration`（累計時間），次數以 `session` 去重（即時模式一次只算一次）。

---

## 4. API 設計（Cloudflare Pages Functions）

### 4.1 驗證、安全標頭與防閃爍機制

- **環境密鑰**：`AUTH_TOKEN`（僅存於 Cloudflare Pages 專案環境變數，不在網頁介面顯示）。
- **頁面保護（`src/index.ts` Hono 路由）**：存取 `/` 或 `/index.html` 時透過 `hono/cookie` 檢查 `airasr_auth` Cookie；未驗證直接回傳 `302 Found` 導向 `/login.html` 避免前端閃爍，通過後才轉發 `env.ASSETS.fetch(req)`。
- **API 保護（Hono Middleware）**：除 `/api/health`、`/api/login` 與 `/api/logout` 外，先驗證 `airasr_auth` Cookie 或 `Authorization: Bearer <AUTH_TOKEN>`（擇一通過），驗證失敗直接回傳 `401`，不觸碰 KV。
- **安全標頭**：透過 Hono Middleware 統一附加 `Content-Security-Policy`（含 `media-src 'self' blob:` 支援 5 秒回放）、`X-Content-Type-Options: nosniff`、`X-Frame-Options: DENY`、`Referrer-Policy: same-origin`、`Permissions-Policy: microphone=(self)`。
- **統一回應格式**：成功 `{ "ok": true, ... }`；失敗 `{ "ok": false, "code": "<code>", "message": "<msg>" }`（錯誤碼：`auth`、`bad_request`、`no_source`、`rate_limit`、`timeout`、`network`、`server`）。

### 4.2 端點清單（共 6 支）

| 方法與路徑             | 用途                                              | 請求內容                                                                                                                                                    | 成功回應                                                                                                             | KV 消耗            |
| ---------------------- | ------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------- | ------------------ |
| `GET /api/health`      | 健康檢查（免驗證）                                | 無                                                                                                                                                          | `{ ok: true, time }`                                                                                                 | 0                  |
| `POST /api/login`      | 網頁登入驗證並寫入 `SHA-256` 衍生 Cookie（30 天） | `{ token }`                                                                                                                                                 | 設定 `Set-Cookie: airasr_auth=<sha256>; HttpOnly; Secure; SameSite=Lax; Path=/; Max-Age=2592000` 並回 `{ ok: true }` | 0                  |
| `POST /api/logout`     | 清除登入 Cookie                                   | 無                                                                                                                                                          | 設定 `Set-Cookie: airasr_auth=; HttpOnly; Secure; SameSite=Lax; Path=/; Max-Age=0` 並回 `{ ok: true }`               | 0                  |
| `GET /api/settings`    | 網頁與客戶端共用讀取雲端設定                      | 無                                                                                                                                                          | `{ ok: true, settings }`                                                                                             | 1 Read             |
| `PUT /api/settings`    | 儲存雲端設定（內容無變更時略過寫入）              | `{ settings }`                                                                                                                                              | `{ ok: true, settings, written: true\|false }`                                                                       | 1 Read + 0~1 Write |
| `POST /api/transcribe` | 單次音訊／音檔（原檔透傳或分塊）轉寫代理          | `multipart/form-data`：`file`（audio/wav 或透傳之音檔與 MIME）、`provider`（`groq`\|`google`\|`mistral`）、`timestamps`（`0`\|`1`）、`useVocab`（`0`\|`1`） | `{ ok: true, text, lines, elapsed }`                                                                                 | 1 Read             |
| `POST /api/polish`     | 文字潤飾代理（僅用於單次音訊轉寫）                | `{ text }`                                                                                                                                                  | `{ ok: true, text, polished }`                                                                                       | 1 Read             |

### 4.3 套件與維護指令（`package.json`）

- **執行期依賴**：`hono`、`preact`、`zod`
- **開發依賴**：`esbuild`、`typescript`、`wrangler`、`@cloudflare/workers-types`、`@biomejs/biome`

```json
{
  "scripts": {
    "dev": "wrangler pages dev public --kv=SETTINGS_KV",
    "predev": "node scripts/build.mjs",
    "build": "node scripts/build.mjs",
    "lint": "biome check .",
    "check": "biome check . && tsc --noEmit && node scripts/build.mjs",
    "test": "node scripts/build.mjs && node --test tests/",
    "kv:export": "wrangler kv key get --binding=SETTINGS_KV settings --remote > settings-backup.json",
    "kv:import": "wrangler kv key put --binding=SETTINGS_KV settings --path=settings-backup.json --remote"
  }
}
```

---

## 5. 供應商能力矩陣與協定細節

### 5.1 單次轉寫來源（固定 3 組）

| 供應商      | 詞彙參數                        | 時間戳自動粒度   | 語言選項（傳入代碼）                                                 | 輸出風格             | 特殊規則                              |
| ----------- | ------------------------------- | ---------------- | -------------------------------------------------------------------- | -------------------- | ------------------------------------- |
| **groq**    | `prompt`（逗號串接）            | `word`＋規則分行 | 自動、中文 (`zh`)、英文 (`en`)（強制辨識）                           | 無                   | —                                     |
| **google**  | `custom_vocabulary`（字串陣列） | `word`＋規則分行 | 自動、台灣繁體 (`cmn-Hant-TW`)、簡體 (`cmn-Hans-CN`)、英文 (`en-US`) | `verbatim` / `smart` | 互斥優先序：`smart > 時間戳 > 詞彙`。 |
| **mistral** | `context_bias`（同名多欄位）    | `segment`        | 自動、中文 (`zh`)、英文 (`en`)                                       | 無                   | —                                     |

### 5.2 即時轉寫來源（固定 1 組）

| 供應商     | 連線方式                                                | 音訊規格                                         | 語言選項（傳入代碼）                                                 | 詞彙參數           | 完成判定                                                                                                                                                                        |
| ---------- | ------------------------------------------------------- | ------------------------------------------------ | -------------------------------------------------------------------- | ------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **google** | `wss://…` 附加 `?key=<key>`，`setup` 等 `setupComplete` | PCM16 16 kHz mono，每 100 ms（3200 bytes）送一塊 | 自動、台灣繁體 (`cmn-Hant-TW`)、簡體 (`cmn-Hans-CN`)、英文 (`en-US`) | `customVocabulary` | 送 `audioStreamEnd: true` 後，等結束之後的 `generationComplete`、正常關閉（1000）或已收過文字且靜默 4 秒（上限 5 秒）；結束前最後一句已定稿且之後沒再講話、或整段沒講話時不等。 |

### 5.3 後處理來源（固定 `openai` 格式）

| 格式       | 請求網址規則                                                   | 認證標頭                      | 請求格式                                                                   | 失敗處理                                        |
| ---------- | -------------------------------------------------------------- | ----------------------------- | -------------------------------------------------------------------------- | ----------------------------------------------- |
| **openai** | 端點填入 Base URL，去除尾端 `/` 後固定附加 `/chat/completions` | `Authorization: Bearer <key>` | `{ model, messages: [{ role: "user", content: prompt + "\n\n" + text }] }` | 20 秒逾時或任何錯誤（含 429）不重試，退回原文。 |

---

## 6. 網頁端 UI 設計（Cloudflare Pages，深色繁體中文）

### 6.1 登入頁（`/login.html`）

置中深色卡片，單一密碼輸入框＋「登入」按鈕；送出 `POST /api/login` 通過後由後端設置 `HttpOnly` Cookie 並跳轉 `/`；密碼錯誤顯示紅字提示。

### 6.2 主介面（頂部固定單行導覽列：轉寫 / 設定，右側「登出」）

- 頂部固定單行導覽列（`airasr`＋`轉寫` / `設定` 分段切換＋右側「登出」）；主內容置於頂欄下方獨立捲動容器（`scrollbar-gutter: stable both-edges`，避免捲動條出現時擠壓內容位移），居中寬度上限 `840px`。
- 全站字號規範：標題（品牌、登入標題、卡片標題）統一 `16px`，其餘正文、表單、按鈕、標籤與提示統一 `14px`。

1. **轉寫頁**：
   - **上方共用控制列＋並排輸入卡（桌面左右兩欄，手機寬度 `≤ 680px` 堆疊為單欄，執行期間互鎖）**：
     - **共用控制列**：轉寫來源下拉（`groq` / `google` / `mistral`，存於 `localStorage`）與「詞彙表」勾選開關（存於 `localStorage`）。
     - **左側錄音卡**：右上角提供固定寬度的「測試麥克風」按鈕（於記憶體錄製 5 秒 16 kHz mono WAV 並立即透過瀏覽器 `<audio>` 回放，測試期間計時上限切為 `0:05`，不呼叫轉寫 API、與轉寫操作互鎖）；主體為計時器（`0:00 / 1:00`，錄音上限與 5 秒測試皆套用 `+0.5 秒` 尾巴與精確 `floor` 對齊時間軸）與 dB 對數音量條；底部左側為「文字潤飾」勾選開關（存於 `localStorage`），右側為「開始錄音／停止並轉寫／取消」（固定 60 秒上限；啟動期間鎖定防連點，錄音 `< 1.0 秒` 或整段峰值 `< -60 dBFS` 時不送出轉寫）。
     - **右側音檔卡**：右上角顯示分塊進度；主體為點擊／拖曳選檔框（選檔後原地切換為檔案資訊條，顯示檔名、大小、原檔透傳／轉 WAV 與「更換」「清除」鈕）；底部左側為「時間戳」勾選開關（存於 `localStorage`，Google 互斥時顯示提示），右側為「開始轉寫／取消」；長音檔分塊轉寫採每完成一塊即時追加結果，開啟時間戳時由前端將第 2 段起的 `[m:ss]` 加上該段起始秒數偏移以連續接續；音檔轉寫不套用文字潤飾。
   - **下方共用結果區**：
     - 標題旁顯示字數，預設可直接編輯的多行 `<textarea>`（發生錯誤時直接顯示錯誤訊息於此區）。
     - 右上角按鈕列：**「還原」**（還原為最初轉寫輸出）＋**「清空」**＋**「複製」**（複製內容並顯示短提示）。

2. **設定頁（3 個頂部分頁＋底部手動儲存列）**：
   - **底部手動儲存列**：靠左排列「儲存設定」按鈕（無變更時停用，點擊儲存後進入 **2 秒冷卻**避免連點）與右側狀態文字（「已同步」／「有未儲存變更」）。
   - **分頁 1 — 轉寫來源**：
     - 頂部四供應商分段切換（`groq` / `google` / `mistral` / `google 即時`，手機寬度 `≤ 680px` 呈 2×2 等寬網格）；表單以雙欄／三欄精簡排布（請求端點、API Key 含內嵌眼睛圖示顯示切換、模型、語言，Google 單次另含 `verbatim`/`smart` 輸出風格；端點與模型皆內建官方預設值）。
     - `google 即時` 填寫請求端點（`wss://…`）、API Key、模型與語言下拉，右側標示「客戶端即時專用」。
   - **分頁 2 — 文字潤飾**：
     - 單一設定表單（全寬 Base URL，OpenAI 相容且請求時固定附加 `/chat/completions`；雙欄模型與 API Key；潤飾提示詞附「還原／清空／複製」工具列與內建預設提示詞），啟用開關改由轉寫頁本地控制。
   - **分頁 3 — 詞彙表**：
     - 頂部顯示「以 `, ` 分隔多個詞彙」提示與去重後有效詞數（`google` 單次時附互斥提示）；啟用開關改由轉寫頁本地控制。
     - 單行輸入框以「`, `」分隔編輯（支援英文／中文逗號與換行貼上，失焦自動整理格式，底層仍以一行一詞 `\n` 存於雲端 KV）；下方列出目前所有詞彙標籤，點擊各詞彙右側 `×` 經確認後刪除並同步更新輸入框。

---

## 7. 本地端 GUI 設計（WinForms / `csc.exe`，深色繁體中文）

### 7.1 編譯與測試指令（`client/build.ps1`、`client/test.ps1`）

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" `
  /target:winexe /platform:x64 /optimize+ `
  /out:client\dist\airasr-client.exe `
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll `
  /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll /r:System.Net.Http.dll `
  client\src\*.cs
```

桌面端單元測試可透過 `.\client\test.ps1` 執行（以相同 `csc.exe` 編譯 `client/tests/ClientTests.cs` 驗證 x64 `INPUT` 結構大小、詞彙解析、金鑰遮罩、上游錯誤擷取與錯誤細節格式、HTTP 狀態碼與例外的錯誤對應（含取消與逾時）、雲端設定格式與設定頁雲端摘要、單次來源正規化、貼上失敗的錯誤對應、剪貼簿歷程記錄開關的判讀與貼完是否還原、快捷鍵規則與觸發邏輯、過時按鍵判斷、貼上前等待修飾鍵的逾時、WAV 封裝、音量比例、膠囊錯誤文字寬度、點擊與拖曳判斷、音量條方向、紀錄格式與統計，跑完自動清除暫存測試檔；控制器的整體流程（重送、Esc、即時斷線）、剪貼簿備份還原與歷程記錄（開啟歷程記錄時的單次、即時、排除內容還原、最後一句後另外複製四種情況，已用暫時的測試程式以真正的貼上程式碼貼進記事本驗證；關閉歷程記錄的路徑未實測）、紀錄捲動尚無自動化測試）。

### 7.2 工作列與主設定視窗（2 分頁，無系統匣與彈窗）

不使用系統匣（`NotifyIcon`），以一般工作列視窗常駐管理；整個程式不彈出任何 `MessageBox` 或自訂彈出視窗（懸浮膠囊除外），未設定雲端連線或發生狀態提示時僅顯示於介面提示文字或膠囊。介面採原生 WinForms `TableLayoutPanel` / `FlowLayoutPanel` DPI 自適應佈局，全視窗統一使用 `Microsoft YaHei 11pt`，並透過 DWM 設定深色純黑標題列與視窗邊框；視窗內容區預設 `640 × 540` 邏輯 px（不含標題列與邊框），也是最小尺寸，可以拉大或最大化。

1. **分頁 1 — 設定**：
   - **雲端連線**：網頁網址（`cloudUrl`）、連線密碼（同 `AUTH_TOKEN`，遮罩＋顯示切換）、「立即同步」按鈕、「開啟網頁」按鈕，以及單行唯讀雲端摘要（顯示最後同步時間，以及同步下來的設定中網址、金鑰、模型齊全的單次來源與即時來源是否已設定，例如「已同步 05-12 14:30，已設定 groq、google、mistral、google 即時」，名稱本身就看得出是單次還是即時；都沒有時寫「尚未設定任何來源」；本機選的單次來源不列在這裡；未設定時顯示引導）。
   - **聽寫模式**：單選 `單次聽寫` / `即時聽寫`（固定切換觸發、上限 60 秒、`Esc` 取消）。
   - **快捷鍵**：按鍵錄製框（可用：單獨一個 `Left Ctrl` 或 `Right Ctrl`（放開時觸發，按住期間按了其他鍵就不觸發）、`Ctrl`（可加 `Shift`）加一個字母、數字或功能鍵、`Alt` 或 `Shift` 加一個功能鍵；修飾鍵嚴格區分左右；不可用：單獨一般鍵與功能鍵、`Win`、`F12`、`Ctrl + Alt`、左右同鍵、超過 3 鍵與常用快捷鍵保留清單；規則依 `RegisterHotKey`、Microsoft 鍵盤設計指南與 Wispr Flow 的快捷鍵規則；存檔時另以 `RegisterHotKey` 試註冊偵測已被其他執行中程式占用的組合；錄製框與下拉選單同寬，框內只顯示按鍵，提示（`Esc 取消`）與不可用原因（紅字）顯示於框右側，不可用時繼續錄製；錄製中暫停全域快捷鍵，按 `Esc` 或離開錄製框即取消；設定檔中不符規則的快捷鍵於啟動時改回 `Right Ctrl` 並寫入紀錄）。
   - **寫入方式**：下拉選單三選一：`Ctrl + V`、`Ctrl + Shift + V`、`Shift + Insert`（單次模式於結束後整段一次貼上；即時模式於收到 `google` Live 句級定稿時逐段貼上；剪貼簿依 Windows「設定 > 系統 > 剪貼簿 > 剪貼簿歷程記錄」的開關（`HKCU\Software\Microsoft\Clipboard\EnableClipboardHistory`，每次貼上時讀）決定：**開啟時**轉寫文字貼完就留在剪貼簿、不還原，與 Windows 一般的複製相同（`Ctrl+V` 與 Win+V 第一筆都是它，原本的內容在 Win+V 第二筆；貼錯地方時可直接再貼；Win+V 不收的內容，例如檔案總管複製的檔案或超過 4 MB 的圖片，會被換掉；原本的內容帶有不進歷程記錄的標記時，例如密碼管理器複製的，Win+V 裡沒有它，所以照樣還原）；**關閉時**貼完還原原剪貼簿，不影響使用者（剪貼簿被占用時最多等 1 秒，仍失敗就寫一筆「剪貼簿沒有還原」的紀錄，不打斷畫面）。貼上後到還原前，使用者若複製了新東西（剪貼簿序號變了），一律不還原，以免蓋掉。即時模式每一句貼上時加 `ExcludeClipboardContentFromMonitorProcessing` 不進 Win+V，整次結束（含斷線與 `Esc`）時開啟歷程記錄的話再把全文放上剪貼簿一次，Win+V 只多一筆；最後一句之後使用者複製了新東西、或這次每句都還原了原本的內容時，不放全文（這次的文字只在紀錄分頁）。明確失敗（提權視窗、修飾鍵逾時、`SendInput` 被系統拒絕）兩種都把文字留在剪貼簿；按鍵送出後目標程式有沒有收下（例如焦點被點走）系統不會回報，視為成功，開啟歷程記錄時直接再按 `Ctrl+V` 即可，否則從紀錄分頁複製）。
   - **功能開關（存於本地 `local_config.json`）**：`文字潤飾`（`usePolish`，單次聽寫完成後自動呼叫潤飾；即時聽寫時與單次來源一起變灰不能改，但選擇照樣保留）、`詞彙表`（`useVocab`，單次與即時聽寫皆可帶入雲端詞彙清單）、`提示音`（`sound`，75 ms 正弦滑音：開始 420→950 Hz 往上、結束 950→420 Hz 往下，音量指數衰減；非阻塞背景執行緒播放；換聲音前用 `client/sound-preview.ps1` 試聽，目前是其中第 6 組）。
   - **膠囊**：「試錄 5 秒」與「恢復預設位置」兩顆按鈕。試錄叫出膠囊，於記憶體錄製 5 秒 16 kHz mono 音訊（與網頁版相同多錄 0.5 秒，計時停在 `0:05`）後立即回放，回放時計時跟著播放位置、音量條顯示錄到的聲音；不寫入硬碟、不呼叫轉寫 API、不播提示音；試錄中可直接拖曳膠囊調整位置，按 `Esc` 中止，快捷鍵不理會，聽寫進行中不能開始；有錄音等待重送時，試錄結束後放回該膠囊。「恢復預設位置」清除記住的 `capsuleRelX`、`capsuleRelY`，膠囊顯示中時立即移回所在螢幕的底部置中。
2. **分頁 2 — 紀錄**：
   - 頂部單行統計句（句尾以括號標註「**最近 7 天**」）：例如「聽寫 12 次，共 3 分 12 秒、1,234 字（最近 7 天）」，沒有紀錄時顯示「還沒有聽寫紀錄（最近 7 天）」。
   - 單一完整紀錄檢視區（唯讀多行深色文字框，可直接反白選取複製）：永遠完整顯示最近 7 天內所有紀錄（`logs.jsonl`），不設篩選器、清除鈕或額外複製鈕。依時間由上往下排列，最新的在最下面；打開視窗或切到紀錄分頁時捲到底，有新紀錄時只有原本停在最底下才跟著捲，往上翻看舊紀錄時維持位置，反白一律保留；分頁沒顯示時不重組全文；即時模式同一次的整段放在這次最後一句的位置。每筆一行標題、內容縮排於下：標題以來源開頭，名稱就看得出模式：單次為「Groq 3.2 秒，處理 1.1 秒，貼到 Code.exe」（重送時前面加「重送」）；即時模式同一次的各句合成一段「Google 即時 12 秒，貼到 Code.exe」；錯誤直接寫錯誤句（如「轉寫失敗」），只有細節比標題多資訊時才另寫細節行（HTTP 錯誤為「狀態碼」與上游訊息兩行，格式與網頁版相同；回應不是 JSON 或格式不認得時改放原始回應內容，最多 2000 字；即時模式為 WebSocket 關閉代碼與原因，或完整例外訊息鏈）；不知道前景程式時省略「貼到」。「貼到」的程式是文字要貼上那一刻的前景程式（即時模式每一句各自抓），所以錄到一半切到別的視窗時，紀錄寫的是實際貼進去的那個；沒有貼上的錯誤（例如轉寫失敗、即時斷線）記的仍是開始錄音時的前景程式。

### 7.3 懸浮膠囊（`CapsuleForm`）

- **視窗屬性**：`WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST`，支援滑鼠拖曳並將位置記錄於 `local_config.json`（`capsuleRelX`、`capsuleRelY`，相對位置）。
- **固定尺寸幾何**（Per-Monitor DPI 等比縮放，GDI+ 抗鋸齒 + `UpdateLayeredWindow`）：
  - 單次模式：`150 × 48` 邏輯 px，左側 `0:00` 計時器、右側 6 條圓角上下對稱音量波（最新音量在正中間兩條，舊的左右對稱往外推；高度比例與網頁版 `rmsToMeterPercent` 相同，以分貝計算，-52 dB 到 -10 dB 對應空到滿）。
  - 即時模式：沒有預覽文字時與單次膠囊相同；收到預覽文字才接上下方的文字膠囊，句級定稿貼出後收起，等下一句的預覽再出現。有預覽時為 `360 × 82` 邏輯 px，單次膠囊在上、同高文字預覽膠囊在下並重疊 `14`，以半徑 `10` 凹弧融合，上方計時膠囊的受光與單次膠囊相同（不伸縮；預覽文字靠左，超長時保留最新尾端、左側顯示 `…`）。
  - 錯誤提示狀態：`300 × 48` 邏輯 px，隱藏計時器與波形，以亮紅文字置中顯示固定短句 5 秒（集中於 `DictError.cs` 的公開工廠方法，測試以反射逐一檢查每句都放得進膠囊；上游原始訊息只寫紀錄）：「尚未同步雲端設定」、「尚未設定轉寫來源」、「尚未設定即時轉寫來源」、「無法開啟麥克風」、「金鑰無效或沒有權限」、「轉寫失敗，詳情見紀錄」、「即時連線失敗，詳情見紀錄」、「貼上失敗，文字已留在剪貼簿」、「貼上失敗，剪貼簿無法使用」（原因寫在紀錄）。錄音、處理中或試錄時發生的錯誤（例如即時模式某一句貼上失敗）先寫紀錄，不打斷畫面，等回到待機才顯示。
  - 重送：單次送出失敗（任何原因）或傳送中按 `Esc` 時，錄音一律保留在記憶體（不寫硬碟），直到送出成功或使用者放棄。逾時、網路失敗、429、408、5xx 與取消屬於暫時性，膠囊直接顯示「連線逾時／網路連線失敗／服務忙碌／服務暫時異常／已取消傳送，按快捷鍵重送，點此放棄」；其他錯誤（如金鑰無效、轉寫失敗、來源被清掉）先顯示原因 5 秒，再換成「錄音已保留，按快捷鍵重送，點此放棄」。等待重送的膠囊不自動消失（不設時限，避免替使用者決定放棄，也避免下一次按快捷鍵是重送還是新錄音看不出來）；期間出現的其他錯誤同樣顯示 5 秒後換回。按快捷鍵（與開始聽寫同一個觸發：單獨修飾鍵於放開時、組合鍵於按下時）重送並貼到當下前景程式，沿用當時的來源，該來源已不能用時改用目前選的單次來源；重送失敗會再回到等待重送，次數不設上限。只有膠囊正顯示等待重送的提示時，點一下才算放棄（不用 `Esc`：`Esc` 為全域偵測，在任何程式按都會收到，容易誤丟錄音）。點擊與拖曳依 Win32 `DragDetect` 規則區分：按住後任一方向移動超過系統拖曳距離（`SystemInformation.DragSize`）即為拖曳，超過前膠囊不動，放開時只存位置、不會放棄；按住期間被切走而收不到放開時也不當成點擊。關閉程式時保留的錄音一併消失。重送只處理沒拿到文字的錄音；拿到文字卻沒貼上時不另外保留，文字在剪貼簿與紀錄分頁（開啟歷程記錄時 Win+V 第一筆也是它）。
  - 快捷鍵與狀態規則（`DictationController`）：
    - 按鍵以實際發生時間（`GetMessageTime`）判斷；發生在背景工作讓畫面改變（轉寫結果、即時收尾、即時斷線）之前的按鍵不算，避免處理中多按的一下在結果回來後變成重送或新錄音。不使用防連按的固定時間。
    - 處理中（單次傳送、即時收尾）計時格改為置中顯示「處理中」（即時模式下方預覽照常更新），按快捷鍵沒有作用；連按兩下開始又立刻結束時，錄音不到 1 秒直接捨棄，膠囊收起。
    - `Esc`：錄音中放棄這次聽寫；單次傳送中在本機以 `CancellationToken` 中斷 HTTP 連線（已送達伺服器的部分撤不回），錄音轉為等待重送（「已取消傳送，按快捷鍵重送，點此放棄」）；即時收尾中在背景中斷 WebSocket 後直接結束；等待重送時不理會。
    - 計時從麥克風開始收音後才算，與網頁版相同：上限 60 秒，實際多錄 0.5 秒讓計時停在 `1:00`。
    - 即時模式收到什麼就處理什麼：斷線或收尾結束時，還沒等到定稿的預覽文字直接貼上。正常情況是收到句級定稿才逐段貼上。連線失敗（不論有沒有輸出過文字，含按了結束、還在等最後幾句時斷線）一律停止錄音並顯示「即時連線失敗，詳情見紀錄」，紀錄寫伺服器給的原因；有講話卻一句結果都沒收到時同樣顯示這個錯誤。斷線後講的話不會被轉寫；連線物件只在我們自己開始關閉連線後才不回報錯誤。連線就緒前的音訊全部排隊（容量涵蓋 60.5 秒），不丟開頭。
    - 貼上前先等使用者放開 Shift、Ctrl、Alt、Win，再動剪貼簿（等待中按的 Ctrl+C／Ctrl+V 不會和轉寫文字互相蓋掉或重複貼上），避免修飾鍵疊到模擬的貼上按鍵；最多等 2 秒（正常按完組合鍵不到 1 秒就放開，超過多半是正按著鍵做別的事或鍵卡住），逾時不貼上、文字留在剪貼簿並顯示「貼上失敗，文字已留在剪貼簿」，不會卡住後面的貼上。轉寫結果在排入貼上佇列時就寫進紀錄，貼上卡住或失敗也不影響紀錄。
    - 紀錄頁同一次即時聽寫的各句依 `session` 合成一段，就算中間夾著貼上失敗等錯誤也不會被拆開。
- **外觀**：與主視窗相同的深藍灰（`Theme.Surface2`）浮凸外框與內凹區（`CapsuleRenderer.cs` 軟體合成陰影與光暈，無鋸齒），文字一律 `Microsoft YaHei` 粗體 `14` px；渲染細節見 `provider-and-tech-notes.md` §4.4。
- **位置**：以上方計時膠囊左上角為基準，三種版型切換時計時膠囊不移動。多螢幕：膠囊從隱藏到顯示時，出現在當下焦點視窗（`GetForegroundWindow`）所在的螢幕，沒有焦點視窗時（例如剛解鎖、焦點切換中）改用滑鼠所在的螢幕；顯示中換版型不換螢幕。顯示中（錄音、處理中、錯誤、等待重送）使用者把焦點切到另一個螢幕的視窗時，膠囊以同樣的相對位置跟到那個螢幕（`SetWinEventHook(EVENT_SYSTEM_FOREGROUND)`，只在膠囊顯示時掛上）：焦點停 150 ms 才跟，Alt+Tab 等過程中短暫經過的視窗不算；焦點落在工作列、桌面、Alt+Tab 切換畫面、開始功能表等系統介面時不動；拖曳中不動。只移動滑鼠不會換螢幕，焦點視窗本身被移到另一個螢幕（例如 `Win+Shift+方向鍵`）也不跟，等下一次焦點變化。記錄的是相對位置（0～1）而不是螢幕座標：範圍是讓每種版型都完整留在工作區內的計時膠囊左上角區間（左右扣掉即時版型比計時膠囊寬出的一截、下方扣掉即時版型的高度），0 是左（上）緣、1 是右（下）緣，所以換到大小或縮放不同的螢幕時，貼邊的仍貼邊、置中的仍置中；拖曳放開時依計時膠囊中心所在的螢幕換算，拖出範圍外的收回範圍內。尺寸與縮放取自膠囊所在螢幕（`GetDpiForMonitor`），拖到縮放不同的螢幕時跟著換。未記錄（`-1`）時位於所在螢幕工作區底部置中，可於設定頁「膠囊」列按「恢復預設位置」清除。

---

## 8. 實作階段規劃

| 階段                             | 範圍                                                                        | 交付項目與驗證重點                                                                                                                                                                                                                                                                         |
| -------------------------------- | --------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| **Phase 1：Hono 後端與 KV**      | `package.json`、`tsconfig.json`、`scripts/build.mjs`、`shared/**`、`src/**` | `esbuild` 打包 `public/_worker.js`；手動於控制台綁定 `SETTINGS_KV`（不使用 `wrangler.toml`）、Cookie 防閃爍與安全標頭（允許 `microphone=(self)`）、6 支 API、Zod 驗證、三大單次與 `openai` 格式後處理代理、自動時間戳粒度與規則分行、`node --test` 測試、`npm run kv:export`/`kv:import`。 |
| **Phase 2：Preact 網頁前端**     | `frontend/**`、`public/**`                                                  | `esbuild` 打包 `public/dist/bundle.js`；登入頁、深色繁體中文 2 頁介面（整合轉寫頁含並排單次錄音＋5 秒麥克風回放測試＋音檔透傳／6 分鐘靜音切塊＋可編輯／還原結果框；設定頁含來源、潤飾、單框詞彙表與手動儲存 2 秒冷卻）。                                                                   |
| **Phase 3：WinForms 核心與膠囊** | `client/src/**`、`client/build.ps1`                                         | `csc.exe` 編譯通過；工作列常駐、無彈窗 2 分頁深色繁體中文設定視窗（含 5 秒錄音立即回放測試）、7 天自動修剪單檔紀錄與統計、可拖曳固定大小膠囊、Raw Input 單鍵／組合鍵切換快捷鍵（60 秒）、16 kHz WAV 記憶體錄音（不存音檔）、三種貼上與提權偵測保留剪貼簿。                                 |
| **Phase 4：供應商串接與聯調**    | `client/src/Providers.cs`、`GoogleLiveClient.cs`、`CloudClient.cs`          | 客戶端同步 `/api/settings`、單次三供應商與 google Live 即時轉寫、文字潤飾端對端驗證。                                                                                                                                                                                                      |
