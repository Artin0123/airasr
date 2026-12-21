import { Hono } from "hono";
import type { ContentfulStatusCode } from "hono/utils/http-status";
import type { ApiErrorResponse, ErrorCode } from "../shared/types";
import {
  clearAuthCookie,
  isApiAuthenticated,
  isCookieAuthenticated,
  setAuthCookie,
  timingSafeEqual,
} from "./auth";
import { ProviderError, polishText, transcribeWithProvider } from "./providers";
import { loginSchema, polishSchema, putSettingsSchema, transcribeFieldsSchema } from "./schemas";
import { readSettings, writeSettingsIfChanged } from "./storage";

export interface Env {
  AUTH_TOKEN: string;
  SETTINGS_KV: KVNamespace;
  ASSETS: Fetcher;
}

const CSP_HEADER = [
  "default-src 'self'",
  "script-src 'self'",
  "style-src 'self' 'unsafe-inline'",
  "img-src 'self' data:",
  "media-src 'self' blob:",
  "connect-src 'self'",
  "frame-ancestors 'none'",
  "base-uri 'self'",
  "form-action 'self'",
].join("; ");

function errorJson(code: ErrorCode, message: string): ApiErrorResponse {
  return { ok: false, code, message };
}

export function createApp(): Hono<{ Bindings: Env }> {
  const app = new Hono<{ Bindings: Env }>();

  app.use("*", async (c, next) => {
    await next();
    c.header("Content-Security-Policy", CSP_HEADER);
    c.header("X-Content-Type-Options", "nosniff");
    c.header("X-Frame-Options", "DENY");
    c.header("Referrer-Policy", "same-origin");
    c.header("Permissions-Policy", "microphone=(self)");
  });

  app.get("/api/health", (c) => {
    return c.json({ ok: true, time: Date.now() });
  });

  app.post("/api/login", async (c) => {
    const authToken = c.env.AUTH_TOKEN ?? "";
    if (!authToken) {
      return c.json(errorJson("auth", "伺服器尚未設定 AUTH_TOKEN"), 500);
    }

    let body: unknown;
    try {
      body = await c.req.json();
    } catch {
      return c.json(errorJson("bad_request", "無效的 JSON 請求"), 400);
    }

    const parsed = loginSchema.safeParse(body);
    if (!parsed.success) {
      return c.json(errorJson("bad_request", "請輸入連線密碼"), 400);
    }

    if (!timingSafeEqual(parsed.data.token, authToken)) {
      return c.json(errorJson("auth", "密碼錯誤"), 401);
    }

    await setAuthCookie(c, authToken);
    return c.json({ ok: true });
  });

  app.post("/api/logout", (c) => {
    clearAuthCookie(c);
    return c.json({ ok: true });
  });

  app.use("/api/*", async (c, next) => {
    const path = c.req.path;
    if (path === "/api/health" || path === "/api/login" || path === "/api/logout") {
      await next();
      return;
    }

    const authToken = c.env.AUTH_TOKEN ?? "";
    const authed = await isApiAuthenticated(c, authToken);
    if (!authed) {
      return c.json(errorJson("auth", "未授權或登入已逾期"), 401);
    }

    await next();
  });

  app.get("/api/settings", async (c) => {
    const settings = await readSettings(c.env.SETTINGS_KV);
    return c.json({ ok: true, settings });
  });

  app.put("/api/settings", async (c) => {
    let body: unknown;
    try {
      body = await c.req.json();
    } catch {
      return c.json(errorJson("bad_request", "無效的 JSON 請求"), 400);
    }

    const parsed = putSettingsSchema.safeParse(body);
    if (!parsed.success) {
      return c.json(errorJson("bad_request", "設定格式驗證失敗"), 400);
    }

    const result = await writeSettingsIfChanged(c.env.SETTINGS_KV, parsed.data.settings);
    return c.json({ ok: true, settings: result.settings, written: result.written });
  });

  app.post("/api/transcribe", async (c) => {
    let formData: FormData;
    try {
      formData = await c.req.formData();
    } catch {
      return c.json(errorJson("bad_request", "請以 multipart/form-data 上傳音訊"), 400);
    }

    const rawFile = formData.get("file");
    if (!(rawFile instanceof File) || rawFile.size === 0) {
      return c.json(errorJson("bad_request", "缺少音訊檔案"), 400);
    }

    const parsedFields = transcribeFieldsSchema.safeParse({
      provider: formData.get("provider"),
      timestamps: formData.get("timestamps") ?? "0",
      useVocab: formData.get("useVocab") ?? "0",
    });

    if (!parsedFields.success) {
      return c.json(errorJson("bad_request", "轉寫參數格式錯誤"), 400);
    }

    const settings = await readSettings(c.env.SETTINGS_KV);

    try {
      const result = await transcribeWithProvider(
        settings,
        parsedFields.data.provider,
        rawFile,
        parsedFields.data.timestamps === "1",
        parsedFields.data.useVocab === "1",
      );
      return c.json({ ok: true, ...result });
    } catch (err) {
      if (err instanceof ProviderError) {
        // HTTP 401 保留給 airasr 本身登入驗證，避免上游金鑰錯誤把前端踢回 /login.html
        const rawStatus = err.status === 401 ? 502 : err.status;
        const status = (
          rawStatus >= 400 && rawStatus < 600 ? rawStatus : 502
        ) as ContentfulStatusCode;
        return c.json(errorJson(err.code, err.message), status);
      }
      return c.json(errorJson("server", "轉寫處理失敗"), 500);
    }
  });

  app.post("/api/polish", async (c) => {
    let body: unknown;
    try {
      body = await c.req.json();
    } catch {
      return c.json(errorJson("bad_request", "無效的 JSON 請求"), 400);
    }

    const parsed = polishSchema.safeParse(body);
    if (!parsed.success) {
      return c.json(errorJson("bad_request", "請提供欲潤飾之文字"), 400);
    }

    const settings = await readSettings(c.env.SETTINGS_KV);
    const result = await polishText(settings, parsed.data.text);
    return c.json({ ok: true, ...result });
  });

  const protectIndex = async (c: {
    env: Env;
    req: { raw: Request };
    redirect: (loc: string, status?: 302) => Response;
  }) => {
    const authed = await isCookieAuthenticated(
      c as unknown as Parameters<typeof isCookieAuthenticated>[0],
      c.env.AUTH_TOKEN ?? "",
    );
    if (!authed) {
      return c.redirect("/login.html", 302);
    }
    return c.env.ASSETS.fetch(c.req.raw);
  };

  app.get("/", protectIndex);
  app.get("/index.html", protectIndex);

  app.all("*", async (c) => {
    const res = await c.env.ASSETS.fetch(c.req.raw);
    if (c.req.path.startsWith("/css/") || c.req.path.startsWith("/dist/")) {
      const next = new Response(res.body, res);
      next.headers.set("Cache-Control", "no-cache");
      return next;
    }
    return res;
  });

  return app;
}

const app = createApp();
export default app;
