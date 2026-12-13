import { render } from "preact";
import { useCallback, useEffect, useRef, useState } from "preact/hooks";
import { createEmptySettings, type Settings } from "../shared/types";
import { ApiError, fetchSettings, logout } from "./api";
import { SettingsPage } from "./components/SettingsPage";
import { Toast, type ToastState } from "./components/Toast";
import { TranscribePage } from "./components/TranscribePage";

type PageKey = "transcribe" | "settings";

function App() {
  const [page, setPage] = useState<PageKey>("transcribe");
  const [settings, setSettings] = useState<Settings>(() => createEmptySettings());
  const [loading, setLoading] = useState(true);
  const [toast, setToast] = useState<ToastState | null>(null);
  const toastTimerRef = useRef<number | null>(null);

  const notify = useCallback((message: string, kind: "info" | "success" | "error" = "info") => {
    setToast({ message, kind });
    if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current);
    toastTimerRef.current = window.setTimeout(() => {
      setToast(null);
    }, 2800);
  }, []);

  useEffect(() => {
    let active = true;
    fetchSettings()
      .then((loaded) => {
        if (active) setSettings(loaded);
      })
      .catch((err) => {
        if (!active) return;
        if (err instanceof ApiError) {
          notify(err.message, "error");
        } else {
          notify("無法讀取雲端設定", "error");
        }
      })
      .finally(() => {
        if (active) setLoading(false);
      });

    return () => {
      active = false;
      if (toastTimerRef.current) window.clearTimeout(toastTimerRef.current);
    };
  }, [notify]);

  return (
    <div class="app-shell">
      <header class="topbar">
        <div class="topbar-inner">
          <div class="topbar-left">
            <span class="brand">airasr</span>
            <nav class="top-nav" aria-label="主導覽">
              <button
                type="button"
                class={`top-nav-btn${page === "transcribe" ? " active" : ""}`}
                aria-current={page === "transcribe" ? "page" : undefined}
                onClick={() => setPage("transcribe")}
              >
                轉寫
              </button>
              <button
                type="button"
                class={`top-nav-btn${page === "settings" ? " active" : ""}`}
                aria-current={page === "settings" ? "page" : undefined}
                onClick={() => setPage("settings")}
              >
                設定
              </button>
            </nav>
          </div>

          <button type="button" class="logout-btn" onClick={() => void logout()}>
            登出
          </button>
        </div>
      </header>

      <div class="app-scroll">
        <main class="main-content">
          {loading ? (
            <div class="hint-text">載入中...</div>
          ) : page === "transcribe" ? (
            <TranscribePage settings={settings} onNotify={notify} />
          ) : (
            <SettingsPage settings={settings} onSaved={setSettings} onNotify={notify} />
          )}
        </main>
      </div>

      <Toast toast={toast} />
    </div>
  );
}

const rootEl = document.getElementById("app");
if (rootEl) {
  render(<App />, rootEl);
}
