import type { ErrorCode, Settings, SingleProvider } from "../shared/types";
import { parseVocab } from "../shared/vocab";
import {
  formatSegmentsToLines,
  formatWordsToLines,
  type SegmentTimestamp,
  type WordTimestamp,
} from "./lines";

export class ProviderError extends Error {
  readonly code: ErrorCode;
  readonly status: number;

  constructor(code: ErrorCode, message: string, status = 502) {
    super(message);
    this.code = code;
    this.status = status;
  }
}

export function mapHttpStatusToErrorCode(status: number): ErrorCode {
  if (status === 401 || status === 403) return "auth";
  if (status === 429) return "rate_limit";
  if (status === 400 || status === 413 || status === 422) return "bad_request";
  return "server";
}

function extractUpstreamError(rawText: string): string {
  const trimmed = rawText.trim();
  if (!trimmed) return "";
  try {
    const raw = JSON.parse(trimmed) as unknown;
    const parsed = (Array.isArray(raw) ? raw[0] : raw) as {
      error?: string | { message?: string };
      message?: string;
      detail?: string | { msg?: string }[];
    } | null;
    if (!parsed || typeof parsed !== "object") return trimmed.slice(0, 2000);
    if (typeof parsed.error === "string" && parsed.error.trim()) return parsed.error.trim();
    if (
      parsed.error &&
      typeof parsed.error === "object" &&
      typeof parsed.error.message === "string" &&
      parsed.error.message.trim()
    ) {
      return parsed.error.message.trim();
    }
    if (typeof parsed.message === "string" && parsed.message.trim()) return parsed.message.trim();
    if (typeof parsed.detail === "string" && parsed.detail.trim()) return parsed.detail.trim();
    if (
      Array.isArray(parsed.detail) &&
      typeof parsed.detail[0]?.msg === "string" &&
      parsed.detail[0].msg.trim()
    ) {
      return parsed.detail[0].msg.trim();
    }
  } catch {
    // 非 JSON 時直接使用原始純文字
  }
  return trimmed.slice(0, 2000);
}

function errorMessageForCode(code: ErrorCode): string {
  switch (code) {
    case "timeout":
      return "連線逾時，請稍後再試";
    case "network":
      return "網路連線失敗";
    case "no_source":
      return "尚未設定轉寫來源";
    default:
      return "上游服務發生錯誤";
  }
}

async function fetchWithTimeout(
  url: string,
  init: RequestInit,
  timeoutMs = 20_000,
): Promise<Response> {
  try {
    return await fetch(url, { ...init, signal: AbortSignal.timeout(timeoutMs) });
  } catch (err) {
    if (err instanceof Error && (err.name === "TimeoutError" || err.name === "AbortError")) {
      throw new ProviderError("timeout", errorMessageForCode("timeout"), 504);
    }
    throw new ProviderError("network", errorMessageForCode("network"), 502);
  }
}

async function ensureOkOrThrow(res: Response): Promise<void> {
  if (res.ok) return;
  const code = mapHttpStatusToErrorCode(res.status);
  let detail = "";
  try {
    detail = extractUpstreamError(await res.text());
  } catch {
    detail = "";
  }
  const message = detail ? `${res.status}\n${detail}` : String(res.status);
  throw new ProviderError(code, message, res.status);
}

function arrayBufferToBase64(buffer: ArrayBuffer): string {
  const bytes = new Uint8Array(buffer);
  const chunkSize = 0x4000;
  let binary = "";
  for (let i = 0; i < bytes.length; i += chunkSize) {
    binary += String.fromCharCode(...bytes.subarray(i, i + chunkSize));
  }
  return btoa(binary);
}

function parseSecondsOffset(raw?: string): number {
  if (!raw) return 0;
  const num = Number.parseFloat(raw.replace(/s$/i, ""));
  return Number.isFinite(num) ? num : 0;
}

export interface TranscribeResult {
  text: string;
  lines: string[];
  elapsed: number;
}

interface ProviderOutput {
  text: string;
  lines: string[];
}

async function transcribeGroq(
  settings: Settings,
  file: File,
  timestamps: boolean,
  vocabTerms: string[],
): Promise<ProviderOutput> {
  const cfg = settings.sources.single.groq;
  if (!cfg.endpoint.trim() || !cfg.key.trim() || !cfg.model.trim()) {
    throw new ProviderError("no_source", "尚未完整設定 groq 轉寫來源", 400);
  }

  const form = new FormData();
  form.append("file", file, file.name || "audio.wav");
  form.append("model", cfg.model.trim());
  if (cfg.lang && cfg.lang !== "auto") {
    form.append("language", cfg.lang);
  }
  if (vocabTerms.length > 0) {
    form.append("prompt", vocabTerms.join(", "));
  }
  if (timestamps) {
    form.append("response_format", "verbose_json");
    form.append("timestamp_granularities[]", "word");
  } else {
    form.append("response_format", "json");
  }

  const res = await fetchWithTimeout(cfg.endpoint.trim(), {
    method: "POST",
    headers: { Authorization: `Bearer ${cfg.key.trim()}` },
    body: form,
  });
  await ensureOkOrThrow(res);

  const data = (await res.json()) as {
    text?: string;
    words?: Array<{ word?: string; start?: number; end?: number }>;
  };

  if (timestamps && Array.isArray(data.words) && data.words.length > 0) {
    const words: WordTimestamp[] = data.words.map((w) => ({
      word: w.word ?? "",
      start: Number(w.start ?? 0),
      end: Number(w.end ?? 0),
    }));
    return formatWordsToLines(words);
  }

  return { text: (data.text ?? "").trim(), lines: [] };
}

async function transcribeMistral(
  settings: Settings,
  file: File,
  timestamps: boolean,
  vocabTerms: string[],
): Promise<ProviderOutput> {
  const cfg = settings.sources.single.mistral;
  if (!cfg.endpoint.trim() || !cfg.key.trim() || !cfg.model.trim()) {
    throw new ProviderError("no_source", "尚未完整設定 mistral 轉寫來源", 400);
  }

  const form = new FormData();
  form.append("file", file, file.name || "audio.wav");
  form.append("model", cfg.model.trim());
  if (cfg.lang && cfg.lang !== "auto") {
    form.append("language", cfg.lang);
  }
  for (const term of vocabTerms) {
    form.append("context_bias", term);
  }
  if (timestamps) {
    form.append("response_format", "verbose_json");
    form.append("timestamp_granularities[]", "segment");
  }

  const res = await fetchWithTimeout(cfg.endpoint.trim(), {
    method: "POST",
    headers: { Authorization: `Bearer ${cfg.key.trim()}` },
    body: form,
  });
  await ensureOkOrThrow(res);

  const data = (await res.json()) as {
    text?: string;
    segments?: Array<{ text?: string; start?: number; end?: number }>;
  };

  if (timestamps && Array.isArray(data.segments) && data.segments.length > 0) {
    const segments: SegmentTimestamp[] = data.segments.map((s) => ({
      text: s.text ?? "",
      start: Number(s.start ?? 0),
      end: Number(s.end ?? 0),
    }));
    return formatSegmentsToLines(segments);
  }

  return { text: (data.text ?? "").trim(), lines: [] };
}

async function transcribeGoogle(
  settings: Settings,
  file: File,
  timestamps: boolean,
  vocabTerms: string[],
): Promise<ProviderOutput> {
  const cfg = settings.sources.single.google;
  if (!cfg.endpoint.trim() || !cfg.key.trim() || !cfg.model.trim()) {
    throw new ProviderError("no_source", "尚未完整設定 google 轉寫來源", 400);
  }

  const audioBuffer = await file.arrayBuffer();
  const base64Audio = arrayBufferToBase64(audioBuffer);
  const mimeType = file.type || "audio/wav";

  const transcriptionConfig: Record<string, unknown> = {};
  if (cfg.lang && cfg.lang !== "auto") {
    transcriptionConfig.language_codes = [cfg.lang];
  }

  // 互斥優先序：smart > 時間戳 > 詞彙
  const effectiveTimestamps = cfg.variant === "verbatim" && timestamps;
  if (cfg.variant === "smart") {
    transcriptionConfig.mode = "smart";
    if (vocabTerms.length > 0) {
      transcriptionConfig.custom_vocabulary = vocabTerms;
    }
  } else if (effectiveTimestamps) {
    transcriptionConfig.mode = {
      type: "verbatim",
      timestamp_granularities: ["word"],
    };
  } else if (vocabTerms.length > 0) {
    transcriptionConfig.custom_vocabulary = vocabTerms;
  }

  const payload: Record<string, unknown> = {
    model: cfg.model.trim(),
    input: [
      {
        type: "audio",
        data: base64Audio,
        mime_type: mimeType,
      },
    ],
  };

  if (Object.keys(transcriptionConfig).length > 0) {
    payload.generation_config = {
      transcription_config: transcriptionConfig,
    };
  }

  const res = await fetchWithTimeout(cfg.endpoint.trim(), {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      "x-goog-api-key": cfg.key.trim(),
    },
    body: JSON.stringify(payload),
  });
  await ensureOkOrThrow(res);

  const data = (await res.json()) as {
    steps?: Array<{
      content?: Array<{
        type?: string;
        text?: string;
        annotations?: Array<{
          type?: string;
          text?: string;
          start_offset?: string;
          end_offset?: string;
        }>;
      }>;
    }>;
  };

  const wordAnnotations: WordTimestamp[] = [];
  const textParts: string[] = [];

  for (const step of data.steps ?? []) {
    for (const content of step.content ?? []) {
      if (content.type === "text" && content.text) {
        textParts.push(content.text);
      }
      for (const ann of content.annotations ?? []) {
        if (ann.type === "word_info" && ann.text) {
          wordAnnotations.push({
            word: ann.text,
            start: parseSecondsOffset(ann.start_offset),
            end: parseSecondsOffset(ann.end_offset),
          });
        }
      }
    }
  }

  if (effectiveTimestamps && wordAnnotations.length > 0) {
    return formatWordsToLines(wordAnnotations);
  }

  return { text: textParts.join("").trim(), lines: [] };
}

export async function transcribeWithProvider(
  settings: Settings,
  provider: SingleProvider,
  file: File,
  timestamps: boolean,
  useVocab: boolean,
): Promise<TranscribeResult> {
  const startMs = Date.now();
  const vocabTerms = useVocab ? parseVocab(settings.vocab.text) : [];

  let out: ProviderOutput;
  if (provider === "groq") {
    out = await transcribeGroq(settings, file, timestamps, vocabTerms);
  } else if (provider === "mistral") {
    out = await transcribeMistral(settings, file, timestamps, vocabTerms);
  } else {
    out = await transcribeGoogle(settings, file, timestamps, vocabTerms);
  }

  return {
    ...out,
    elapsed: Number(((Date.now() - startMs) / 1000).toFixed(2)),
  };
}

export async function polishText(
  settings: Settings,
  text: string,
): Promise<{ text: string; polished: boolean }> {
  const polish = settings.polish;
  if (!polish.endpoint.trim() || !polish.key.trim() || !polish.model.trim() || !text.trim()) {
    return { text, polished: false };
  }

  const baseUrl = polish.endpoint.trim().replace(/\/+$/, "");
  const url = `${baseUrl}/chat/completions`;
  const prompt = polish.prompt.trim();
  const content = prompt ? `${prompt}\n\n${text}` : text;

  try {
    const res = await fetchWithTimeout(
      url,
      {
        method: "POST",
        headers: {
          "Content-Type": "application/json",
          Authorization: `Bearer ${polish.key.trim()}`,
        },
        body: JSON.stringify({
          model: polish.model.trim(),
          messages: [{ role: "user", content }],
        }),
      },
      20_000,
    );

    if (!res.ok) {
      return { text, polished: false };
    }

    const data = (await res.json()) as {
      choices?: Array<{ message?: { content?: string } }>;
    };
    const out = data.choices?.[0]?.message?.content?.trim();
    if (!out) {
      return { text, polished: false };
    }

    return { text: out, polished: true };
  } catch {
    return { text, polished: false };
  }
}
