import { useEffect, useRef, useState } from "preact/hooks";
import {
  DEFAULT_ENDPOINTS,
  DEFAULT_MODELS,
  DEFAULT_POLISH_PROMPT,
  type GoogleVariant,
  type Settings,
  type SingleProvider,
} from "../../shared/types";
import { parseVocab, parseVocabInput } from "../../shared/vocab";
import { ApiError, saveSettings } from "../api";
import { SecretInput } from "./SecretInput";
import { Select } from "./Select";

const GOOGLE_LANG_OPTIONS = [
  { value: "auto", label: "自動偵測" },
  { value: "cmn-Hant-TW", label: "台灣繁體 (cmn-Hant-TW)" },
  { value: "cmn-Hans-CN", label: "簡體 (cmn-Hans-CN)" },
  { value: "en-US", label: "英文 (en-US)" },
];

const WHISPER_LANG_OPTIONS = [
  { value: "auto", label: "自動偵測" },
  { value: "zh", label: "中文 (zh)" },
  { value: "en", label: "英文 (en)" },
];

const GOOGLE_VARIANT_OPTIONS = [
  { value: "verbatim", label: "verbatim（逐字）" },
  { value: "smart", label: "smart（智慧潤飾）" },
];

interface SettingsPageProps {
  settings: Settings;
  onSaved: (next: Settings) => void;
  onNotify: (message: string, kind?: "info" | "success" | "error") => void;
}

type TabKey = "sources" | "polish" | "vocab";
type SourceKey = SingleProvider | "google_live";
type BaseSourcePatch = Partial<{ endpoint: string; key: string; model: string; lang: string }>;

const SOURCE_TABS: readonly { key: SourceKey; label: string }[] = [
  { key: "groq", label: "groq" },
  { key: "google", label: "google" },
  { key: "mistral", label: "mistral" },
  { key: "google_live", label: "google 即時" },
];

const SOURCE_HINTS: Record<SourceKey, { endpoint: string; key: string; model: string }> = {
  groq: {
    endpoint: DEFAULT_ENDPOINTS.groq,
    key: "gsk_...",
    model: DEFAULT_MODELS.groq,
  },
  google: {
    endpoint: DEFAULT_ENDPOINTS.google,
    key: "AIzaSy...",
    model: DEFAULT_MODELS.google,
  },
  mistral: {
    endpoint: DEFAULT_ENDPOINTS.mistral,
    key: "mstrl_...",
    model: DEFAULT_MODELS.mistral,
  },
  google_live: {
    endpoint: DEFAULT_ENDPOINTS.google_live,
    key: "AIzaSy...",
    model: DEFAULT_MODELS.google_live,
  },
};

function cloneSettings(s: Settings): Settings {
  return JSON.parse(JSON.stringify(s)) as Settings;
}

export function SettingsPage({ settings, onSaved, onNotify }: SettingsPageProps) {
  const [tab, setTab] = useState<TabKey>("sources");
  const [sourceTab, setSourceTab] = useState<SourceKey>("groq");
  const [draft, setDraft] = useState<Settings>(() => cloneSettings(settings));
  const [vocabInput, setVocabInput] = useState<string>(() =>
    parseVocab(settings.vocab.text).join(", "),
  );
  const [saving, setSaving] = useState(false);
  const [cooldown, setCooldown] = useState(false);
  const cooldownTimerRef = useRef<number | null>(null);

  useEffect(() => {
    setDraft(cloneSettings(settings));
    setVocabInput(parseVocab(settings.vocab.text).join(", "));
  }, [settings]);

  useEffect(() => {
    return () => {
      if (cooldownTimerRef.current) window.clearTimeout(cooldownTimerRef.current);
    };
  }, []);

  const dirty = JSON.stringify(draft) !== JSON.stringify(settings);

  const handleSave = async () => {
    if (!dirty || saving || cooldown) return;
    setSaving(true);
    try {
      const res = await saveSettings(draft);
      onSaved(res.settings);
      onNotify(res.written ? "設定已儲存至雲端" : "設定無變更，略過寫入", "success");

      setCooldown(true);
      cooldownTimerRef.current = window.setTimeout(() => {
        setCooldown(false);
      }, 2000);
    } catch (err) {
      if (err instanceof ApiError) {
        onNotify(err.message, "error");
      } else {
        onNotify("儲存失敗，請稍後再試", "error");
      }
    } finally {
      setSaving(false);
    }
  };

  const updateCurrentSource = (patch: BaseSourcePatch) => {
    if (sourceTab === "google_live") {
      setDraft((p) => ({
        ...p,
        sources: {
          ...p.sources,
          realtime: { google: { ...p.sources.realtime.google, ...patch } },
        },
      }));
      return;
    }
    setDraft((p) => ({
      ...p,
      sources: {
        ...p.sources,
        single: {
          ...p.sources.single,
          [sourceTab]: { ...p.sources.single[sourceTab], ...patch },
        },
      },
    }));
  };

  const updateGoogleVariant = (variant: GoogleVariant) => {
    setDraft((p) => ({
      ...p,
      sources: {
        ...p.sources,
        single: {
          ...p.sources.single,
          google: { ...p.sources.single.google, variant },
        },
      },
    }));
  };

  const updatePolish = (patch: Partial<Settings["polish"]>) => {
    setDraft((p) => ({ ...p, polish: { ...p.polish, ...patch } }));
  };

  const updateVocab = (patch: Partial<Settings["vocab"]>) => {
    setDraft((p) => ({ ...p, vocab: { ...p.vocab, ...patch } }));
  };

  const vocabList = parseVocab(draft.vocab.text);
  const vocabCount = vocabList.length;

  const handleVocabInput = (raw: string) => {
    setVocabInput(raw);
    updateVocab({ text: parseVocabInput(raw).join("\n") });
  };

  const handleVocabBlur = () => {
    setVocabInput(parseVocab(draft.vocab.text).join(", "));
  };

  const handleRemoveVocab = (term: string) => {
    if (!window.confirm(`確定要刪除詞彙「${term}」嗎？`)) return;
    const next = vocabList.filter((item) => item !== term);
    updateVocab({ text: next.join("\n") });
    setVocabInput(next.join(", "));
  };

  const handleCopyPrompt = async () => {
    if (!draft.polish.prompt) return;
    try {
      await navigator.clipboard.writeText(draft.polish.prompt);
      onNotify("已複製到剪貼簿", "success");
    } catch {
      onNotify("複製失敗，請手動選取複製", "error");
    }
  };
  const isRealtime = sourceTab === "google_live";
  const currentSource = isRealtime
    ? draft.sources.realtime.google
    : draft.sources.single[sourceTab];
  const currentHints = SOURCE_HINTS[sourceTab];
  const langOptions =
    sourceTab === "google" || isRealtime ? GOOGLE_LANG_OPTIONS : WHISPER_LANG_OPTIONS;

  return (
    <div class="page-stack">
      <div class="tabs" role="tablist" aria-label="設定分類">
        <button
          type="button"
          role="tab"
          aria-selected={tab === "sources"}
          class={`tab-btn${tab === "sources" ? " active" : ""}`}
          onClick={() => setTab("sources")}
        >
          轉寫來源
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={tab === "polish"}
          class={`tab-btn${tab === "polish" ? " active" : ""}`}
          onClick={() => setTab("polish")}
        >
          文字潤飾
        </button>
        <button
          type="button"
          role="tab"
          aria-selected={tab === "vocab"}
          class={`tab-btn${tab === "vocab" ? " active" : ""}`}
          onClick={() => setTab("vocab")}
        >
          詞彙表
        </button>
      </div>

      {tab === "sources" && (
        <section class="card">
          <div class="card-header">
            <div class="seg-group provider-seg" role="tablist" aria-label="切換供應商">
              {SOURCE_TABS.map((item) => (
                <button
                  key={item.key}
                  type="button"
                  role="tab"
                  aria-selected={sourceTab === item.key}
                  class={`seg-btn${sourceTab === item.key ? " active" : ""}`}
                  onClick={() => setSourceTab(item.key)}
                >
                  {item.label}
                </button>
              ))}
            </div>

            {isRealtime && <span class="tag">客戶端即時專用</span>}
          </div>

          <div class="form-stack">
            <div class="field">
              <label for="src-endpoint">請求端點</label>
              <input
                id="src-endpoint"
                class="input"
                placeholder={currentHints.endpoint}
                value={currentSource.endpoint}
                onInput={(e) => updateCurrentSource({ endpoint: e.currentTarget.value })}
              />
            </div>

            <div class="field">
              <label for="src-key">API Key</label>
              <SecretInput
                id="src-key"
                placeholder={currentHints.key}
                value={currentSource.key}
                onInput={(key) => updateCurrentSource({ key })}
              />
            </div>

            <div class={sourceTab === "google" ? "grid-3" : "grid-2"}>
              <div class="field">
                <label for="src-model">模型</label>
                <input
                  id="src-model"
                  class="input"
                  placeholder={currentHints.model}
                  value={currentSource.model}
                  onInput={(e) => updateCurrentSource({ model: e.currentTarget.value })}
                />
              </div>

              <div class="field">
                <label for="src-lang">語言</label>
                <Select
                  id="src-lang"
                  value={currentSource.lang}
                  options={langOptions}
                  onChange={(lang) => updateCurrentSource({ lang })}
                />
              </div>

              {sourceTab === "google" && (
                <div class="field">
                  <label for="google-variant">輸出風格</label>
                  <Select
                    id="google-variant"
                    value={draft.sources.single.google.variant}
                    options={GOOGLE_VARIANT_OPTIONS}
                    onChange={(val) => updateGoogleVariant(val as GoogleVariant)}
                  />
                </div>
              )}
            </div>
          </div>
        </section>
      )}

      {tab === "polish" && (
        <section class="card">
          <div class="form-stack">
            <div class="field">
              <label for="polish-endpoint">
                Base URL（OpenAI 相容，自動附加 /chat/completions）
              </label>
              <input
                id="polish-endpoint"
                class="input"
                placeholder="https://api.openai.com/v1"
                value={draft.polish.endpoint}
                onInput={(e) => updatePolish({ endpoint: e.currentTarget.value })}
              />
            </div>

            <div class="grid-2">
              <div class="field">
                <label for="polish-model">模型</label>
                <input
                  id="polish-model"
                  class="input"
                  placeholder="gpt-4o-mini"
                  value={draft.polish.model}
                  onInput={(e) => updatePolish({ model: e.currentTarget.value })}
                />
              </div>

              <div class="field">
                <label for="polish-key">API Key</label>
                <SecretInput
                  id="polish-key"
                  placeholder="sk-..."
                  value={draft.polish.key}
                  onInput={(key) => updatePolish({ key })}
                />
              </div>
            </div>

            <div class="field">
              <div class="field-header">
                <label for="polish-prompt">潤飾提示詞</label>
                <div class="row">
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    disabled={draft.polish.prompt === DEFAULT_POLISH_PROMPT}
                    onClick={() => updatePolish({ prompt: DEFAULT_POLISH_PROMPT })}
                  >
                    還原
                  </button>
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    disabled={!draft.polish.prompt}
                    onClick={() => updatePolish({ prompt: "" })}
                  >
                    清空
                  </button>
                  <button
                    type="button"
                    class="btn btn-sm"
                    disabled={!draft.polish.prompt}
                    onClick={handleCopyPrompt}
                  >
                    複製
                  </button>
                </div>
              </div>
              <textarea
                id="polish-prompt"
                class="textarea"
                rows={6}
                placeholder={DEFAULT_POLISH_PROMPT}
                value={draft.polish.prompt}
                onInput={(e) => updatePolish({ prompt: e.currentTarget.value })}
              />
            </div>
          </div>
        </section>
      )}

      {tab === "vocab" && (
        <section class="card">
          <div class="card-header">
            <span class="hint-text">以「, 」分隔多個詞彙</span>
            <span class="hint-text">有效詞數：{vocabCount}</span>
          </div>

          <div class="field">
            <input
              id="vocab-text"
              type="text"
              aria-label="詞彙表輸入"
              class="input"
              placeholder="例如：Gemini, Kubernetes, BigQuery"
              value={vocabInput}
              onInput={(e) => handleVocabInput(e.currentTarget.value)}
              onBlur={handleVocabBlur}
              onKeyDown={(e) => {
                if (e.key === "Enter") {
                  e.preventDefault();
                  e.currentTarget.blur();
                }
              }}
            />
          </div>

          {vocabList.length > 0 ? (
            <div class="vocab-chips">
              {vocabList.map((term) => (
                <span key={term} class="vocab-chip">
                  <span>{term}</span>
                  <button
                    type="button"
                    class="vocab-chip-del"
                    aria-label={`刪除 ${term}`}
                    onClick={() => handleRemoveVocab(term)}
                  >
                    ×
                  </button>
                </span>
              ))}
            </div>
          ) : (
            <div class="hint-text vocab-empty">尚未加入詞彙</div>
          )}
        </section>
      )}

      {/* D11：不另設連線測試 API，直接以實際轉寫／聽寫回應驗證連線與金鑰 */}
      <div class="save-bar">
        <button
          type="button"
          class="btn btn-primary"
          disabled={!dirty || saving || cooldown}
          onClick={handleSave}
        >
          {saving ? "儲存中..." : cooldown ? "已儲存" : "儲存設定"}
        </button>

        <span class={`save-status${dirty ? " dirty" : ""}`}>
          {dirty ? "有未儲存變更" : "已同步"}
        </span>
      </div>
    </div>
  );
}
