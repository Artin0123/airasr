# airasr 供應商實測紀錄與技術規格參考

本文件保存與目前架構直接相關的供應商協定細節、實測行為、演算法參數與 Windows 桌面端技術規格，作為獨立查閱依據。來源選擇（單次 `groq`、`google`、`mistral`；即時 `google`）為個人使用偏好。

---

## 1. 轉寫來源實測行為與參數規格

### 1.1 語言參數（`lang`）與實測效果

不指定語言（自動偵測）時，四個來源對單一中文音訊皆能正確辨識；指定語言時，各家實際效果與代碼規範如下：

| 來源                    | 參數名稱                        | 可用選項（傳入值）                                                   | 實測行為與注意事項                                                                                                                           |
| ----------------------- | ------------------------------- | -------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------- |
| **groq**（單次）        | `language`（ISO-639-1）         | 自動、中文 (`zh`)、英文 (`en`)                                       | 嚴格驗證代碼（傳 `zh-TW` 會回 400）。對**純語言音訊有強制效果**（純中文傳 `en` 會強制亂譯為英文）；中英混合音訊下三種設定皆保留所有句子。    |
| **mistral**（單次）     | `language`（兩碼）              | 自動、中文 (`zh`)、英文 (`en`)                                       | 嚴格驗證代碼（傳 `zh-TW` 會回 422）。`voxtral-small-transcribe-3` 在自動偵測與指定語言下皆可保留中英混合句子（舊版模型曾有 `zh` 漏英情形）。 |
| **google**（單次）      | `language_codes`（BCP-47 陣列） | 自動、台灣繁體 (`cmn-Hant-TW`)、簡體 (`cmn-Hans-CN`)、英文 (`en-US`) | 自動偵測偏向簡體；`Hant`/`Hans` 文字代碼決定輸出繁體或簡體（地區碼不影響字體）。`en-US` 僅作提示，不強制改寫混合音訊。                       |
| **google**（即時 Live） | `languageCodes`（BCP-47 陣列）  | 同上                                                                 | 與單次行為一致：`cmn-Hant-TW` 穩定輸出繁體、`cmn-Hans-CN` 輸出簡體。                                                                         |

### 1.2 時間戳粒度與自動對應策略

前端音檔轉寫僅提供單一「啟用時間戳」開關，後端依各來源實測最穩定的粒度自動對應：

| 來源        | 支援粒度                          | 後端自動選用         | 實測理由與回應欄位                                                                                                                                                                                                      |
| ----------- | --------------------------------- | -------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **groq**    | `segment`、`word`                 | **`word`＋規則分行** | 實測開啟詞彙（`prompt`）時，`segment` 會將整段多句合併為 1 段而失效；固定走 `word`（`response_format=verbose_json`、`timestamp_granularities[]=word`，讀頂層 `words[]` 的 `{word, start, end}`）在開關詞彙下皆穩定。    |
| **google**  | 僅 `word`                         | **`word`＋規則分行** | API 僅提供字詞時間戳（`mode: { type: "verbatim", timestamp_granularities: ["word"] }`），讀 `steps[0].content[0].annotations[]` 中 `type == "word_info"` 的 `text`、`start_offset`、`end_offset`（格式如 `"0.100s"`）。 |
| **mistral** | `segment` 或 `word`（一次僅一種） | **`segment`**        | 實測 `segment`（`response_format=verbose_json`、`timestamp_granularities[]=segment`）分句自然且時間邊界含空隙、準確度高；結果位於 `segments[]` 的 `{text, start, end}`。                                                |

### 1.3 詞彙參數、`google` 單次 REST 格式與互斥規則

**`google`（單次）Interactions API 協定規格**：

- **端點與驗證**：預設 `POST https://generativelanguage.googleapis.com/v1beta/interactions`，以 `x-goog-api-key: <key>` 標頭驗證。
- **請求主體（Inline 音訊 `< 20 MB`）**：

  ```json
  {
    "model": "gemini-transcribe-1",
    "input": [
      { "type": "audio", "data": "<base64>", "mime_type": "audio/wav" }
    ],
    "generation_config": {
      "transcription_config": {
        "language_codes": ["cmn-Hant-TW"],
        "custom_vocabulary": ["..."],
        "mode": { "type": "verbatim", "timestamp_granularities": ["word"] }
      }
    }
  }
  ```

  - 語言為自動偵測時省略 `language_codes`（或傳空陣列）。
- **回應讀取**：
  - 純文字轉寫：依序串接 `steps[].content[]` 中 `type == "text"` 的 `text`（對應 SDK 的 `output_text`）。
  - 字詞時間戳：讀取 `steps[].content[].annotations[]` 中 `type == "word_info"` 的 `text`、`start_offset`、`end_offset`（格式如 `"0.100s"`）。

| 來源                    | 詞彙參數格式                                                         | 備註                         |
| ----------------------- | -------------------------------------------------------------------- | ---------------------------- |
| **groq**                | `prompt`：單一字串，以 `", "` 串接詞彙                               | 端點填入完整請求網址。       |
| **mistral**             | `context_bias`：multipart 多個同名欄位，每詞一個欄位                 | 端點填入完整請求網址。       |
| **google**（單次）      | `generation_config.transcription_config.custom_vocabulary`：字串陣列 | 受互斥規則限制（見下）。     |
| **google**（即時 Live） | `setup.inputAudioTranscription.customVocabulary`：字串陣列           | 即時無時間戳與風格，無互斥。 |

**`google`（單次）輸出風格與互斥優先序**：

- 輸出風格：
  - `verbatim`（預設）：不傳 `mode`，逐字轉錄並保留 `um` / `uh` 等贅字。
  - `smart`：傳 `mode: "smart"`，去除贅字且實測可能改寫或刪減句子內容。
- 互斥優先序：**`smart` > 時間戳 > 詞彙**（API 明確拒絕同時使用，違規直接回 400）：
  - 來源為 `smart` 時：不可啟用時間戳（可使用詞彙）。
  - 來源為 `verbatim` 且開啟時間戳時：不可帶入詞彙。

### 1.4 `google` Gemini Live 即時串流協定

1. **連線網址**：完整 WSS 網址附加 `?key=<key>`（已有 query 則以 `&key=` 續接）；任何錯誤紀錄輸出前必須遮罩 API Key 與 URL 編碼形式。
2. **握手（`setup`）**：

   ```json
   {
     "setup": {
       "model": "models/<model>",
       "generationConfig": { "responseModalities": ["TEXT"] },
       "inputAudioTranscription": {
         "customVocabulary": ["..."],
         "languageCodes": ["cmn-Hant-TW"]
       }
     }
   }
   ```

   - 伺服器對 `setup` 欄位執行嚴格驗證，不可填入未定義欄位或 `mode`，否則會在 `setupComplete` 前以關閉碼 `1007` 斷線。
   - 等待收到 `setupComplete` 後才開始傳送音訊。
3. **音訊串流**：每 100 ms 傳送 3200 bytes（16 kHz mono PCM16）base64 封裝於 `realtimeInput.audio`（`mimeType: "audio/pcm;rate=16000"`）；結束錄音時傳送 `{ "realtimeInput": { "audioStreamEnd": true } }`。
4. **接收事件**：
   - `serverContent.interimInputTranscription.text`：暫時結果，僅更新膠囊的預覽文字膠囊（有文字才出現，定稿貼出後收起），不寫入目標程式。
   - `serverContent.inputTranscription.text`：句級定稿，逐段透過選定的貼上方式寫入目標程式。
5. **收尾完成條件**（規則與 zenasr 實測過的相同）：送出 `audioStreamEnd: true` 後，伺服器不會主動斷線，符合以下任一條件即視為正常完成（等待上限 5 秒）：
   - 收到 `audioStreamEnd` **之後**的 `generationComplete`。之前收到的屬於錄音中途的語音回合，後面可能還有定稿要來，不算完成（否則講完一句又講第二句、講到一半按結束時會立刻關閉，第二句的定稿收不到）。
   - 候選完成：結束前同一回合已收到定稿與 `generationComplete`，之後沒有再送出有聲的音訊（peak ≥ -60 dBFS，`AudioCapture.IsVoiced`），按結束時直接完成，不等（講完停頓一下才按結束時，伺服器不會再送完成訊號）。
   - 伺服器正常關閉（關閉碼 `1000`）。
   - 已收到過轉寫文字，且自結束發起或最後一則伺服器訊息（取較晚者）起靜默滿 4 秒（沒有其他完成訊號時的退路）。
   - 整段錄音都沒講話（peak < -60 dBFS）且沒收過文字：送完結束訊號就關閉，不等。
   - 有講話但連線還沒就緒：排隊的音訊等連上（最多到連線逾時）再送出並照上面的規則收尾，不丟掉開頭講的話。

### 1.5 HTTP 429 與錯誤碼處理

- 所有轉寫來源與後處理來源收到 HTTP `429` 一律**不重試**，立即回傳 `rate_limit`（短句提示使用者稍後再試），避免請求卡住等待。
- 狀態碼映射：`401`/`403` → `auth`、`429` → `rate_limit`、`400`/`413`/`422` → `bad_request`、其餘 5xx → `server`；連線逾時 → `timeout`、網路錯誤 → `network`。

---

## 2. 文字後處理（潤飾）協定規格（`openai` 格式）

端點欄位填入 Base URL，發送請求時去除尾端 `/` 後固定附加 `/chat/completions`；提示詞與逐字稿以 `<潤飾提示詞>\n\n<逐字稿>` 組合送出；只要已填寫端點、Key 與模型且收到請求即執行潤飾（網頁端由轉寫頁 `localStorage` 開關決定是否呼叫 `/api/polish`）；逾時 20 秒或任何錯誤皆不重試，靜默退回原始轉寫文字。

| 格式       | 請求網址                          | 認證標頭                      | 請求主體                                                                 | 回應文字抽取位置             |
| ---------- | --------------------------------- | ----------------------------- | ------------------------------------------------------------------------ | ---------------------------- |
| **openai** | `POST <baseUrl>/chat/completions` | `Authorization: Bearer <key>` | `{ "model": "...", "messages": [{ "role": "user", "content": "..." }] }` | `choices[0].message.content` |

---

## 3. 演算法規格

### 3.1 字詞時間戳規則分行（`word` → `[m:ss] 一行一句`）

依序套用以下規則（不靠 AI 補標點）：

1. 遇句末標點（`。！？；`、英文 `. ! ? ;`）斷行，排除英文常見縮寫與小數點。
2. 相鄰詞時間間隔 `>= 1.0` 秒時斷行；若目前行內少於 3 個詞且不到 8 個字則不斷行（避免單一短詞孤立成行）。
3. 單行超過 `12` 秒或超過 `80` 字（中日韓 `36` 字）時，優先於子句標點切分，無標點則於行內最大時間間隔處切分。
4. 詞彙接合：中日韓字元相鄰不補空白，拉丁字母／數字相鄰且原本無空白時補一個半形空格。

### 3.2 網頁端音檔處理與長音檔靜音點切塊（瀏覽器端）

- **小檔原檔透傳**：檔案大小 `<= 12 MB` 且為常見支援格式（`.mp3`、`.wav`、`.m4a`、`.ogg`、`.flac`）時，直接以原檔位元組與對應 MIME 送至 `/api/transcribe`，不經解碼膨脹。
- **大檔解碼與靜音切塊**：檔案超過 12 MB 或需切塊／轉檔時，以瀏覽器內建 `Web Audio API`（`AudioContext.decodeAudioData` + `OfflineAudioContext`）解碼重取樣為 16 kHz mono PCM16 WAV（速率 32 KB/s，6 分鐘約 11.5 MB WAV / ~15.4 MB Base64，安全低於 `groq` 25 MB 與 `google` inline 20 MB 限制，亦避開 `google` 單次 10 分鐘音檔靜默退化問題）；不支援的格式直接提示瀏覽器無法解碼。
- 切塊門檻：以每段上限 `360` 秒（6 分鐘）動態等分剩餘長度計算目標切點，於每個目標切點前後 `60` 秒範圍內，以 `20 ms` frame 計算能量，依序嘗試 `500 ms` → `300 ms` → `150 ms` 三段滑動視窗尋找視窗內最大 frame 能量 `<= -40 dB` 的最低能量位置作為下刀點（若皆未達門檻則退回 `500 ms` 最低能量處）。
- **單次錄音時間軸與無效音訊過濾**：單次錄音（60 秒上限）與 5 秒測試皆於實際錄音時長加上 `TAIL_SECONDS = 0.5` 秒並以 `100 ms` 輪詢精確 `floor` 顯示，讓上限秒數（`0:05`／`1:00`）自然停留 0.5 秒且錄音／回放時間軸完全對齊；單次錄音結束時若 `< 1.0` 秒或整段峰值 `< -60 dBFS`（`0.001`）則直接攔截不送轉寫。
- **5 秒麥克風回放測試**：網頁錄音模式提供「測試麥克風」按鈕，於記憶體錄製 5.5 秒 16 kHz mono WAV 後以 `Blob` URL 透過瀏覽器音訊元件立即回放（計時上限切換為 `0:05`，播完釋放 URL，不呼叫轉寫 API，與錄音／音檔轉寫互鎖）。

---

## 4. Windows 桌面端（WinForms / `csc.exe`）技術規格

### 4.1 編譯環境限制

- 採用系統內建 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`（.NET Framework 4.x / **C# 5**），零外部 SDK 或 DLL 依賴。
- 啟動時須設定 `ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072` 啟用 TLS 1.2，確保能正常連線 Cloudflare Pages 與各上游 HTTPS / WSS 端點。

### 4.2 錄音、無效音訊過濾與 5 秒麥克風回放測試

- 使用 `winmm.dll`（`waveInOpen` / `waveInAddBuffer`）直接於記憶體擷取 16 kHz mono 16-bit PCM；全程不寫入硬碟音檔，送完 API 即釋放。
- 單次聽寫結束時檢查：錄音時長 `< 1.0` 秒或整段峰值 `< -60 dBFS` 視為無效錄音，不送出轉寫請求。
- **5 秒麥克風回放測試**：於設定視窗點選後在記憶體錄製 5 秒 16 kHz mono PCM16，封裝為記憶體 WAV 並以 `System.Media.SoundPlayer` 立即回放（不寫入硬碟、不呼叫轉寫 API、與聽寫流程互鎖）。

### 4.3 貼上寫入、提權偵測與剪貼簿備份還原

- **剪貼簿備份**：列舉目前所有格式並複製記憶體區塊（`HGLOBAL`）格式的位元組；略過 GDI handle 格式（`2`, `3`, `9`, `14`）與私有／保留區間（`0x0080–0x00BF`、`0x0300–0x03FF`），圖片由 `CF_DIB` 涵蓋。
- **按鍵模擬防迴圈與 x64 結構對齊**：以 `SendInput` 送出 `Ctrl+V`、`Ctrl+Shift+V` 或 `Shift+Insert` 時，於 `dwExtraInfo` 填入固定標記（`0x5A454E41`），Raw Input 全域快捷鍵監聽端見到該標記即忽略；`INPUT` union 包含 `MOUSEINPUT` 確保 x64 結構大小為 40 bytes。
- **背景串行貼上佇列**：單次轉寫與即時句級定稿統一送入單一背景串行佇列執行貼上與本地紀錄追加，維持寫入順序且不阻塞 UI 執行緒。
- **失敗與提權視窗（UIPI）處理**：
  - 貼上前嘗試檢查前景視窗進程權限（若 `OpenProcess` 失敗回傳拒絕存取，判定為高權限目標）。
  - 每次都先備份原剪貼簿：開啟失敗時完全不動；寫入轉寫文字失敗時把已清空的原內容寫回去（`WriteBackup`，加排除格式，不會被 Win+V 重複記），文字不在剪貼簿。判定為高權限視窗、修飾鍵逾時未放開，或 `SendInput` 回傳的事件數少於送出數（系統拒絕，例如鎖定畫面、UAC 安全桌面）時，將轉寫結果**保留於剪貼簿（不還原）**。
  - 貼上成功後是否還原依剪貼簿歷程記錄的開關（讀 `HKCU\Software\Microsoft\Clipboard\EnableClipboardHistory`，只有 DWORD 1 算開，沒有這個值或其他型別都當成關閉）：開啟時不還原，轉寫文字就是目前的剪貼簿，也是 Win+V 第一筆；關閉時等目標程式讀走（120 ms）再還原。開啟時若原本的內容帶 `ExcludeClipboardContentFromMonitorProcessing` 或 `CanIncludeInClipboardHistory`=0（密碼管理器等），Win+V 沒有它，照樣還原；剪貼簿若還是自己上一次寫的（即時模式上一句本身帶排除標記）則不算。兩種模式都以 `GetClipboardSequenceNumber` 判斷使用者在等待中有沒有複製新東西，有就不還原（實測沒有人複製時，寫入後 1.5 秒內序號不會自己變，歷程記錄服務讀取不影響序號）。判斷集中在 `PasteInjector.ShouldRestore`。
  - 即時模式每句加 `ExcludeClipboardContentFromMonitorProcessing` 不進 Win+V（實測歷程記錄約 230 ms 才讀剪貼簿，句子之間通常超過這個時間，不排除會一句一筆）。整次結束時，開啟歷程記錄、且剪貼簿序號還是自己最後寫的，才把全文放上剪貼簿一次（使用者在最後一句之後複製了東西，或剛還原了原本的內容，就不放）；寫入失敗時放回原本的內容。
  - `SendInput` 成功但目標程式沒收下（例如焦點被點走）系統不會回報，無法偵測；開啟歷程記錄時轉寫文字就在剪貼簿，直接再貼即可，否則從紀錄分頁複製。
  - Win+V 只能在最上面新增或刪除項目，不能插入中間，所以「轉寫文字進 Win+V」與「目前剪貼簿維持原本內容」無法同時成立且順序一致：試過還原後以 `SetHistoryItemAsContent` 設回原本那筆，順序不變；讓原本的內容重新被記一次再刪舊的那筆雖然可行，但每次多等約 250 ms，且釘選會掉、檔案與大圖片仍不一致，所以不採用。

### 4.4 懸浮膠囊渲染（GDI+ `UpdateLayeredWindow`）

- 啟動建立任何視窗前先啟用 Per-Monitor DPI 感知，所有幾何座標乘以目前螢幕縮放比例，避免分層點陣圖被系統拉伸模糊。
- 視窗樣式：`WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST`。
- 幾何尺寸（邏輯 px，圓角半徑皆 `10`）：
  - 單次模式：`150 × 48`，左區計時器 `0:00`，右區 6 條圓角上下對稱音量波（最高 `20`）。
  - 即時模式：沒有預覽文字時就是單次膠囊；有預覽文字時是 `360 × 82`，即「單次膠囊（上，內容位置不變）」＋「同高 `48` 的文字膠囊（下）」重疊 `14`，兩者以半徑 `10` 凹弧融合成一條封閉路徑（外框、內凹區、陰影都由同一條路徑產生，沒有疊加接縫）。光場只有一層，兩個光源各對齊一個框：頂部反光對齊上方計時膠囊的框（與單次膠囊一模一樣，預覽出現或收起時計時膠囊看起來完全一樣，測試逐像素比對），底部回光對齊下方文字膠囊的框（寬度跟著文字膠囊，高度是單次膠囊的 1.6 倍：預覽框是一大片平的底色，原高度看不出來；最高到離頂邊約 61 邏輯 px，不碰到接合處）。底部回光的強度在兩種版型都是 CSS 原值的 2 倍（原值在深色底上幾乎看不出來），只影響底部十來列，計時膠囊的上半部與接合處不變；中間沒有第二道反光。光場降到 0 的最後一段改用三次曲線淡出（`CapsuleRenderer.SmoothFadeOut`）：CSS 色標之間是直線，在融合外形中間那一大片平的底色上，反光從「一路變暗」突然變成「完全不變」的地方，眼睛會看成一道弧線。
  - 錯誤提示狀態：`300 × 48`，隱藏計時器與波形，以亮紅文字置中顯示短句 5 秒，底色不變。
- 浮凸樣式（`CapsuleRenderer.cs`）：寬 `4` 的凸起外框包住同心內凹區（內圓角 = 外圓角 − 外框寬），外陰影、內陰影、上方亮面光暈與內凹區錯位光場對應 CSS `box-shadow` / `radial-gradient`。GDI+ 沒有模糊、`SetClip` 也不做反鋸齒，因此改以軟體合成：形狀先畫成反鋸齒 alpha 遮罩，陰影以三次 box blur 近似高斯模糊（sigma = CSS blur ÷ 2），所有圖層以遮罩相乘後疊加。這部分只在版型、尺寸或 DPI 改變時重算並快取，每幀只疊上計時器、音量條與文字。
- 文字：計時器、預覽文字、錯誤訊息皆為 `Microsoft YaHei` 粗體 `14` px（隨 DPI 縮放），並以中文字「國」的字面（實際筆畫）高度在各自膠囊中垂直置中，所以各行在膠囊中的位置一致、不隨內容跳動。
- 即時預覽文字：放得下時靠左顯示；超出寬度時保留最右邊（最新）的字、左側改為 `…`，新字進來時整行往左推；量測與繪製共用同一個 `StringFormat`，不從代理字組中間切開。
- 位置：以上方計時膠囊左上角為基準（設定檔存所在螢幕工作區內的相對位置 `capsuleRelX`、`capsuleRelY`，換算見 `CapsuleForm.AnchorRange`），三種版型切換時計時膠囊不移動；視窗四周另留 `16` 給外陰影。
