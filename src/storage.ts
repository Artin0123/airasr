import { createEmptySettings, type Settings } from "../shared/types";

export const SETTINGS_KEY = "settings";

function canonicalWithoutUpdatedAt(settings: Settings): string {
  const { updatedAt: _ignored, ...rest } = settings;
  return JSON.stringify(rest);
}

export async function readSettings(kv: KVNamespace): Promise<Settings> {
  const raw = await kv.get(SETTINGS_KEY);
  if (!raw) {
    return createEmptySettings();
  }
  try {
    return JSON.parse(raw) as Settings;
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
