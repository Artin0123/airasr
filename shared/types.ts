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
  enabled: boolean;
  endpoint: string;
  key: string;
  model: string;
  prompt: string;
}

export interface VocabSettings {
  enabled: boolean;
  text: string;
}

export interface Settings {
  updatedAt: number;
  activeSingle: SingleProvider | "";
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

export function createEmptySettings(): Settings {
  return {
    updatedAt: 0,
    activeSingle: "",
    sources: {
      single: {
        groq: { endpoint: "", key: "", model: "", lang: "auto" },
        google: { endpoint: "", key: "", model: "", lang: "auto", variant: "verbatim" },
        mistral: { endpoint: "", key: "", model: "", lang: "auto" },
      },
      realtime: {
        google: { endpoint: "", key: "", model: "", lang: "auto" },
      },
    },
    polish: {
      enabled: false,
      endpoint: "",
      key: "",
      model: "",
      prompt: "",
    },
    vocab: {
      enabled: false,
      text: "",
    },
  };
}
