# airasr 實作進度清單

## Phase 1：Hono 後端與 KV

- [x] 初始化專案設定：`package.json`、`tsconfig.json`、`biome.json`、`.gitignore` 並安裝依賴
- [x] 建立共用型別與工具：`shared/types.ts`、`shared/vocab.ts`
- [x] 建立建置腳本：`scripts/build.mjs`
- [x] 建立後端核心：`src/auth.ts`、`src/schemas.ts`、`src/storage.ts`、`src/lines.ts`、`src/providers.ts`、`src/index.ts`
- [x] 建立單元測試：`tests/` 並通過 `npm run check` 與 `npm test`

## Phase 2：Preact 網頁前端

- [x] 建立基礎靜態頁與樣式：`public/login.html`、`public/index.html`、`public/css/style.css`
- [x] 建立前端核心模組：`frontend/api.ts`、`frontend/audio-wav.ts`、`frontend/main.tsx`
- [x] 建立前端頁面元件：`frontend/components/Toast.tsx`、`TranscribePage.tsx`、`SettingsPage.tsx`
- [x] 建置並驗證 `public/dist/bundle.js` 與前後端整合

## Phase 3：WinForms 核心與膠囊

- [x] 建立編譯腳本與資料模型：`client/build.ps1`、`client/src/Models.cs`、`LocalStore.cs`、`LogStore.cs`
- [x] 建立音訊、提示音與快捷鍵：`AudioCapture.cs`、`SoundCue.cs`、`HotkeyManager.cs`
- [x] 建立貼上寫入與懸浮膠囊：`PasteInjector.cs`、`CapsuleForm.cs`
- [x] 建立設定視窗與主流程：`SettingsForm.cs`、`DictationController.cs`、`Program.cs`（工作列常駐、無彈窗）
- [x] 通過 `csc.exe` 編譯驗證

## Phase 4：供應商串接與聯調

- [ ] 實作雲端同步：`client/src/CloudClient.cs`
- [ ] 實作單次與潤飾：`client/src/Providers.cs`
- [ ] 實作即時串流：`client/src/GoogleLiveClient.cs`
- [ ] 全專案編譯、靜態檢查與測試收尾
