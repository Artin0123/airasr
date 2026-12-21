import {
  createEmptySettings,
  DEFAULT_ENDPOINTS,
  DEFAULT_MODELS,
  DEFAULT_POLISH_PROMPT,
  type Settings,
} from "../shared/types";
import { settingsSchema } from "./schemas";

export const SETTINGS_KEY = "settings";

function canonicalWithoutUpdatedAt(settings: Settings): string {
  const { updatedAt: _ignored, ...rest } = settings;
  return JSON.stringify(rest);
}

function fillSettingsDefaults(settings: Settings): Settings {
  const { groq, google, mistral } = settings.sources.single;
  const rtGoogle = settings.sources.realtime.google;
  return {
    ...settings,
    sources: {
      single: {
        groq: {
          ...groq,
          endpoint: groq.endpoint || DEFAULT_ENDPOINTS.groq,
          model: groq.model || DEFAULT_MODELS.groq,
        },
        google: {
          ...google,
          endpoint: google.endpoint || DEFAULT_ENDPOINTS.google,
          model: google.model || DEFAULT_MODELS.google,
        },
        mistral: {
          ...mistral,
          endpoint: mistral.endpoint || DEFAULT_ENDPOINTS.mistral,
          model: mistral.model || DEFAULT_MODELS.mistral,
        },
      },
      realtime: {
        google: {
          ...rtGoogle,
          endpoint: rtGoogle.endpoint || DEFAULT_ENDPOINTS.google_live,
          model: rtGoogle.model || DEFAULT_MODELS.google_live,
        },
      },
    },
    polish: {
      ...settings.polish,
      prompt: settings.polish.prompt || DEFAULT_POLISH_PROMPT,
    },
  };
}

export async function readSettings(kv: KVNamespace): Promise<Settings> {
  const raw = await kv.get(SETTINGS_KEY);
  if (!raw) {
    return createEmptySettings();
  }
  try {
    const parsed = settingsSchema.safeParse(JSON.parse(raw));
    if (parsed.success) {
      return fillSettingsDefaults(parsed.data);
    }
    return createEmptySettings();
  } catch {
    return createEmptySettings();
  }
}

export async function writeSettingsIfChanged(
  kv: KVNamespace,
  incoming: Settings,
  now = Date.now(),
): Promise<{ settings: Settings; written: boolean }> {
  const current = await readSettings(kv);
  if (canonicalWithoutUpdatedAt(current) === canonicalWithoutUpdatedAt(incoming)) {
    return { settings: current, written: false };
  }

  const next: Settings = {
    ...incoming,
    updatedAt: now,
  };
  await kv.put(SETTINGS_KEY, JSON.stringify(next));
  return { settings: next, written: true };
}
