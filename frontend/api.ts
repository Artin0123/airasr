import type { ApiErrorResponse, Settings, SingleProvider } from "../shared/types";

export class ApiError extends Error {
  readonly code: string;
  constructor(code: string, message: string) {
    super(message);
    this.code = code;
  }
}

async function parseJson<T>(res: Response): Promise<T> {
  if (res.status === 401) {
    window.location.href = "/login.html";
    throw new ApiError("auth", "登入已逾期，請重新登入");
  }

  const data = (await res.json()) as (T & { ok: true }) | ApiErrorResponse;
  if (!res.ok || !data.ok) {
    const err = data as ApiErrorResponse;
    throw new ApiError(err.code ?? "server", err.message ?? "請求失敗");
  }
  return data;
}

export async function fetchSettings(): Promise<Settings> {
  const res = await fetch("/api/settings");
  const data = await parseJson<{ ok: true; settings: Settings }>(res);
  return data.settings;
}

export async function saveSettings(
  settings: Settings,
): Promise<{ settings: Settings; written: boolean }> {
  const res = await fetch("/api/settings", {
    method: "PUT",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ settings }),
  });
  return parseJson<{ ok: true; settings: Settings; written: boolean }>(res);
}

export async function transcribeAudio(
  file: Blob,
  fileName: string,
  provider: SingleProvider,
  timestamps: boolean,
  useVocab: boolean,
  signal?: AbortSignal,
): Promise<{ text: string; lines: string[]; elapsed: number }> {
  const form = new FormData();
  form.append("file", file, fileName);
  form.append("provider", provider);
  form.append("timestamps", timestamps ? "1" : "0");
  form.append("useVocab", useVocab ? "1" : "0");

  const res = await fetch("/api/transcribe", {
    method: "POST",
    body: form,
    signal,
  });
  return parseJson<{ ok: true; text: string; lines: string[]; elapsed: number }>(res);
}

export async function polishTranscript(
  text: string,
  signal?: AbortSignal,
): Promise<{ text: string; polished: boolean }> {
  const res = await fetch("/api/polish", {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ text }),
    signal,
  });
  return parseJson<{ ok: true; text: string; polished: boolean }>(res);
}

export async function logout(): Promise<void> {
  await fetch("/api/logout", { method: "POST" });
  window.location.href = "/login.html";
}
