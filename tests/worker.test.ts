import assert from "node:assert/strict";
import test from "node:test";
// @ts-expect-error built artifact from `npm run build`
import worker from "../public/_worker.js";
import { createEmptySettings } from "../shared/types.ts";

function createMockKv() {
  const store = new Map<string, string>();
  let reads = 0;
  let writes = 0;

  return {
    get reads() {
      return reads;
    },
    get writes() {
      return writes;
    },
    async get(key: string) {
      reads += 1;
      return store.get(key) ?? null;
    },
    async put(key: string, value: string) {
      writes += 1;
      store.set(key, value);
    },
  };
}

function createEnv(kv = createMockKv()) {
  return {
    AUTH_TOKEN: "secret-token-123",
    SETTINGS_KV: kv,
    ASSETS: {
      async fetch(req: Request) {
        return new Response(`ASSET:${new URL(req.url).pathname}`, { status: 200 });
      },
    },
  };
}

test("GET /api/health returns ok without auth and includes security headers", async () => {
  const env = createEnv();
  const res = await worker.fetch(new Request("https://example.com/api/health"), env);
  assert.equal(res.status, 200);
  const body = (await res.json()) as { ok: boolean; time: number };
  assert.equal(body.ok, true);
  assert.equal(typeof body.time, "number");
  assert.equal(res.headers.get("X-Frame-Options"), "DENY");
  assert.equal(res.headers.get("Permissions-Policy"), "microphone=(self)");
  assert.ok(res.headers.get("Content-Security-Policy")?.includes("media-src 'self' blob:"));
});

test("GET / redirects unauthenticated user to /login.html", async () => {
  const env = createEnv();
  const res = await worker.fetch(new Request("https://example.com/"), env);
  assert.equal(res.status, 302);
  assert.equal(res.headers.get("Location"), "/login.html");
});

test("GET /api/settings rejects unauthorized requests without touching KV", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const res = await worker.fetch(new Request("https://example.com/api/settings"), env);
  assert.equal(res.status, 401);
  assert.equal(kv.reads, 0);
});

test("POST /api/login sets HttpOnly cookie and grants access to / and /api/settings", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);

  const loginRes = await worker.fetch(
    new Request("https://example.com/api/login", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ token: "secret-token-123" }),
    }),
    env,
  );
  assert.equal(loginRes.status, 200);
  const setCookie = loginRes.headers.get("Set-Cookie") ?? "";
  assert.ok(setCookie.includes("airasr_auth="));
  assert.ok(setCookie.includes("HttpOnly"));

  const cookiePair = setCookie.split(";")[0];

  const pageRes = await worker.fetch(
    new Request("https://example.com/", { headers: { Cookie: cookiePair } }),
    env,
  );
  assert.equal(pageRes.status, 200);
  assert.equal(await pageRes.text(), "ASSET:/");

  const settingsRes = await worker.fetch(
    new Request("https://example.com/api/settings", { headers: { Cookie: cookiePair } }),
    env,
  );
  assert.equal(settingsRes.status, 200);
  const settingsJson = (await settingsRes.json()) as {
    ok: boolean;
    settings: ReturnType<typeof createEmptySettings>;
  };
  assert.equal(settingsJson.ok, true);
  assert.equal(settingsJson.settings.sources.single.groq.lang, "auto");
});

test("PUT /api/settings skips KV write when content is unchanged", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const custom = createEmptySettings();
  custom.sources.single.groq.model = "whisper-large-v3-turbo";

  const put1 = await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings: custom }),
    }),
    env,
  );
  assert.equal(put1.status, 200);
  const json1 = (await put1.json()) as { ok: boolean; written: boolean };
  assert.equal(json1.written, true);
  assert.equal(kv.writes, 1);

  const put2 = await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings: custom }),
    }),
    env,
  );
  assert.equal(put2.status, 200);
  const json2 = (await put2.json()) as { ok: boolean; written: boolean };
  assert.equal(json2.written, false);
  assert.equal(kv.writes, 1);
});

test("POST /api/transcribe maps 429 to rate_limit without retrying", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const settings = createEmptySettings();
  settings.sources.single.groq = {
    endpoint: "https://api.groq.com/openai/v1/audio/transcriptions",
    key: "gsk_test",
    model: "whisper-large-v3-turbo",
    lang: "zh",
  };
  await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings }),
    }),
    env,
  );

  const originalFetch = globalThis.fetch;
  let calls = 0;
  globalThis.fetch = async () => {
    calls += 1;
    return new Response("rate limited", { status: 429 });
  };

  try {
    const form = new FormData();
    form.append("file", new File([new Uint8Array([1, 2, 3])], "test.wav", { type: "audio/wav" }));
    form.append("provider", "groq");
    form.append("timestamps", "0");
    form.append("useVocab", "0");

    const res = await worker.fetch(
      new Request("https://example.com/api/transcribe", {
        method: "POST",
        headers: { Authorization: "Bearer secret-token-123" },
        body: form,
      }),
      env,
    );
    assert.equal(res.status, 429);
    const body = (await res.json()) as { ok: boolean; code: string };
    assert.equal(body.ok, false);
    assert.equal(body.code, "rate_limit");
    assert.equal(calls, 1);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("POST /api/transcribe enforces google mutual exclusion smart > timestamps > vocab", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const settings = createEmptySettings();
  settings.sources.single.google = {
    endpoint: "https://generativelanguage.googleapis.com/v1beta/interactions",
    key: "AIza_test",
    model: "gemini-transcribe-1",
    lang: "cmn-Hant-TW",
    variant: "smart",
  };
  settings.vocab = { text: "Gemini\nKubernetes" };

  await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings }),
    }),
    env,
  );

  const originalFetch = globalThis.fetch;
  let capturedBody: Record<string, unknown> | undefined;
  globalThis.fetch = async (_url, init) => {
    capturedBody = JSON.parse(String(init?.body ?? "{}")) as Record<string, unknown>;
    return new Response(
      JSON.stringify({
        steps: [{ type: "model_output", content: [{ type: "text", text: "測試文字" }] }],
      }),
      { status: 200, headers: { "Content-Type": "application/json" } },
    );
  };

  try {
    const form = new FormData();
    form.append("file", new File([new Uint8Array([1, 2, 3])], "test.wav", { type: "audio/wav" }));
    form.append("provider", "google");
    form.append("timestamps", "1");
    form.append("useVocab", "1");

    const res = await worker.fetch(
      new Request("https://example.com/api/transcribe", {
        method: "POST",
        headers: { Authorization: "Bearer secret-token-123" },
        body: form,
      }),
      env,
    );
    assert.equal(res.status, 200);
    const body = (await res.json()) as { ok: boolean; text: string };
    assert.equal(body.ok, true);
    assert.equal(body.text, "測試文字");

    const gc = (capturedBody as Record<string, unknown> | undefined)?.generation_config as {
      transcription_config?: { mode?: unknown; custom_vocabulary?: string[] };
    };
    assert.equal(gc.transcription_config?.mode, "smart");
    assert.deepEqual(gc.transcription_config?.custom_vocabulary, ["Gemini", "Kubernetes"]);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("POST /api/polish falls back silently to original text on upstream error", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const settings = createEmptySettings();
  settings.polish = {
    endpoint: "https://api.openai.com/v1/",
    key: "sk_test",
    model: "gpt-4o-mini",
    prompt: "修正錯字",
  };
  await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings }),
    }),
    env,
  );

  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () => new Response("error", { status: 429 });

  try {
    const res = await worker.fetch(
      new Request("https://example.com/api/polish", {
        method: "POST",
        headers: auth,
        body: JSON.stringify({ text: "原始文字" }),
      }),
      env,
    );
    assert.equal(res.status, 200);
    const body = (await res.json()) as { ok: boolean; text: string; polished: boolean };
    assert.equal(body.ok, true);
    assert.equal(body.text, "原始文字");
    assert.equal(body.polished, false);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("POST /api/transcribe honors useVocab=1 with configured vocab", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const settings = createEmptySettings();
  settings.sources.single.groq = {
    endpoint: "https://api.groq.com/openai/v1/audio/transcriptions",
    key: "gsk_test",
    model: "whisper-large-v3-turbo",
    lang: "zh",
  };
  settings.vocab = { text: "Gemini\nKubernetes" };

  await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings }),
    }),
    env,
  );

  const originalFetch = globalThis.fetch;
  let capturedPrompt: FormDataEntryValue | null = null;
  globalThis.fetch = async (_url, init) => {
    const body = init?.body as FormData;
    capturedPrompt = body.get("prompt");
    return new Response(JSON.stringify({ text: "測試" }), {
      status: 200,
      headers: { "Content-Type": "application/json" },
    });
  };

  try {
    const form = new FormData();
    form.append("file", new File([new Uint8Array([1, 2, 3])], "test.wav", { type: "audio/wav" }));
    form.append("provider", "groq");
    form.append("timestamps", "0");
    form.append("useVocab", "1");

    const res = await worker.fetch(
      new Request("https://example.com/api/transcribe", {
        method: "POST",
        headers: { Authorization: "Bearer secret-token-123" },
        body: form,
      }),
      env,
    );
    assert.equal(res.status, 200);
    assert.equal(capturedPrompt, "Gemini, Kubernetes");
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("POST /api/polish polishes when configured", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const settings = createEmptySettings();
  settings.polish = {
    endpoint: "https://api.openai.com/v1/",
    key: "sk_test",
    model: "gpt-4o-mini",
    prompt: "修正錯字",
  };
  await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings }),
    }),
    env,
  );

  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () =>
    new Response(JSON.stringify({ choices: [{ message: { content: "潤飾後文字" } }] }), {
      status: 200,
      headers: { "Content-Type": "application/json" },
    });

  try {
    const res = await worker.fetch(
      new Request("https://example.com/api/polish", {
        method: "POST",
        headers: auth,
        body: JSON.stringify({ text: "原始文字" }),
      }),
      env,
    );
    assert.equal(res.status, 200);
    const body = (await res.json()) as { ok: boolean; text: string; polished: boolean };
    assert.equal(body.ok, true);
    assert.equal(body.text, "潤飾後文字");
    assert.equal(body.polished, true);
  } finally {
    globalThis.fetch = originalFetch;
  }
});

test("GET /api/settings strips legacy activeSingle and enabled fields from KV", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const legacyPayload = {
    ...createEmptySettings(),
    activeSingle: "groq",
    polish: {
      enabled: true,
      endpoint: "https://api.openai.com/v1",
      key: "sk_keep",
      model: "gpt-4o-mini",
      prompt: "keep prompt",
    },
    vocab: {
      enabled: true,
      text: "Gemini",
    },
  };
  await kv.put("settings", JSON.stringify(legacyPayload));

  const res = await worker.fetch(
    new Request("https://example.com/api/settings", {
      headers: { Authorization: "Bearer secret-token-123" },
    }),
    env,
  );
  assert.equal(res.status, 200);
  const body = (await res.json()) as { ok: boolean; settings: Record<string, unknown> };
  assert.equal(body.ok, true);
  assert.equal("activeSingle" in body.settings, false);
  const polish = body.settings.polish as Record<string, unknown>;
  const vocab = body.settings.vocab as Record<string, unknown>;
  assert.equal("enabled" in polish, false);
  assert.equal(polish.key, "sk_keep");
  assert.equal("enabled" in vocab, false);
  assert.equal(vocab.text, "Gemini");
});

test("POST /api/transcribe maps upstream 401 to HTTP 502 with raw upstream error message", async () => {
  const kv = createMockKv();
  const env = createEnv(kv);
  const auth = { Authorization: "Bearer secret-token-123", "Content-Type": "application/json" };

  const settings = createEmptySettings();
  settings.sources.single.groq = {
    endpoint: "https://api.groq.com/openai/v1/audio/transcriptions",
    key: "gsk_bad",
    model: "whisper-large-v3",
    lang: "auto",
  };

  await worker.fetch(
    new Request("https://example.com/api/settings", {
      method: "PUT",
      headers: auth,
      body: JSON.stringify({ settings }),
    }),
    env,
  );

  const originalFetch = globalThis.fetch;
  globalThis.fetch = async () =>
    new Response(JSON.stringify({ error: { message: "Invalid API Key" } }), {
      status: 401,
      headers: { "Content-Type": "application/json" },
    });

  try {
    const form = new FormData();
    form.append("file", new File([new Uint8Array([1, 2, 3])], "test.wav", { type: "audio/wav" }));
    form.append("provider", "groq");
    form.append("timestamps", "0");
    form.append("useVocab", "0");

    const res = await worker.fetch(
      new Request("https://example.com/api/transcribe", {
        method: "POST",
        headers: { Authorization: "Bearer secret-token-123" },
        body: form,
      }),
      env,
    );
    assert.equal(res.status, 502);
    const body = (await res.json()) as { ok: boolean; code: string; message: string };
    assert.equal(body.ok, false);
    assert.equal(body.code, "auth");
    assert.equal(body.message, "401\nInvalid API Key");
  } finally {
    globalThis.fetch = originalFetch;
  }
});
