export type SingleProvider = "groq" | "google" | "mistral";
export type RealtimeProvider = "google";
export type GoogleVariant = "verbatim" | "smart";

export type ErrorCode =
  | "auth"
  | "bad_request"
  | "no_source"
  | "rate_limit"
  | "timeout"
  | "network"
  | "server";

export interface SingleSourceBase {
  endpoint: string;
  key: string;
  model: string;
  lang: string;
}

export interface GoogleSingleSource extends SingleSourceBase {
  variant: GoogleVariant;
}

export interface RealtimeSource {
  endpoint: string;
  key: string;
  model: string;
  lang: string;
}

export interface PolishSettings {
  endpoint: string;
  key: string;
  model: string;
  prompt: string;
}

export interface VocabSettings {
  text: string;
}

export interface Settings {
  updatedAt: number;
  sources: {
    single: {
      groq: SingleSourceBase;
      google: GoogleSingleSource;
      mistral: SingleSourceBase;
    };
    realtime: {
      google: RealtimeSource;
    };
  };
  polish: PolishSettings;
  vocab: VocabSettings;
}

export interface ApiErrorResponse {
  ok: false;
  code: ErrorCode;
  message: string;
}

export type ApiOkResponse<T extends Record<string, unknown> = Record<string, never>> = {
  ok: true;
} & T;

export type ApiResponse<T extends Record<string, unknown> = Record<string, never>> =
  | ApiOkResponse<T>
  | ApiErrorResponse;

export const DEFAULT_ENDPOINTS = {
  groq: "https://api.groq.com/openai/v1/audio/transcriptions",
  google: "https://generativelanguage.googleapis.com/v1beta/interactions",
  mistral: "https://api.mistral.ai/v1/audio/transcriptions",
  google_live:
    "wss://generativelanguage.googleapis.com/ws/google.ai.generativelanguage.v1beta.GenerativeService.BidiGenerateContent",
} as const;

export const DEFAULT_MODELS = {
  groq: "whisper-large-v3",
  google: "gemini-transcribe-1",
  mistral: "voxtral-small-transcribe-3",
  google_live: "gemini-transcribe-live-1",
} as const;

export const DEFAULT_POLISH_PROMPT =
  "Fix punctuation, spacing, and obvious ASR typos while preserving the original wording, language, and meaning. Output only the revised text.";

export function createEmptySettings(): Settings {
  return {
    updatedAt: 0,
    sources: {
      single: {
        groq: {
          endpoint: DEFAULT_ENDPOINTS.groq,
          key: "",
          model: DEFAULT_MODELS.groq,
          lang: "auto",
        },
        google: {
          endpoint: DEFAULT_ENDPOINTS.google,
          key: "",
          model: DEFAULT_MODELS.google,
          lang: "auto",
          variant: "verbatim",
        },
        mistral: {
          endpoint: DEFAULT_ENDPOINTS.mistral,
          key: "",
          model: DEFAULT_MODELS.mistral,
          lang: "auto",
        },
      },
      realtime: {
        google: {
          endpoint: DEFAULT_ENDPOINTS.google_live,
          key: "",
          model: DEFAULT_MODELS.google_live,
          lang: "auto",
        },
      },
    },
    polish: {
      endpoint: "",
      key: "",
      model: "",
      prompt: DEFAULT_POLISH_PROMPT,
    },
    vocab: {
      text: "",
    },
  };
}
