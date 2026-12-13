import type { Context } from "hono";
import { deleteCookie, getCookie, setCookie } from "hono/cookie";

export const COOKIE_NAME = "airasr_auth";
const COOKIE_MAX_AGE_SECONDS = 30 * 24 * 60 * 60;

export async function deriveCookieValue(token: string): Promise<string> {
  const data = new TextEncoder().encode(token);
  const digest = await crypto.subtle.digest("SHA-256", data);
  const bytes = new Uint8Array(digest);
  let hex = "";
  for (const byte of bytes) {
    hex += byte.toString(16).padStart(2, "0");
  }
  return hex;
}

export function timingSafeEqual(a: string, b: string): boolean {
  const aBytes = new TextEncoder().encode(a);
  const bBytes = new TextEncoder().encode(b);
  const maxLen = Math.max(aBytes.length, bBytes.length);
  let diff = aBytes.length ^ bBytes.length;

  for (let i = 0; i < maxLen; i++) {
    const x = i < aBytes.length ? aBytes[i] : 0;
    const y = i < bBytes.length ? bBytes[i] : 0;
    diff |= x ^ y;
  }

  return diff === 0;
}

function isSecureRequest(c: Context): boolean {
  try {
    return new URL(c.req.url).protocol === "https:";
  } catch {
    return true;
  }
}

export async function setAuthCookie(c: Context, token: string): Promise<void> {
  const value = await deriveCookieValue(token);
  setCookie(c, COOKIE_NAME, value, {
    httpOnly: true,
    secure: isSecureRequest(c),
    sameSite: "Lax",
    path: "/",
    maxAge: COOKIE_MAX_AGE_SECONDS,
  });
}

export function clearAuthCookie(c: Context): void {
  deleteCookie(c, COOKIE_NAME, {
    path: "/",
    httpOnly: true,
    secure: isSecureRequest(c),
    sameSite: "Lax",
  });
}

export async function isCookieAuthenticated(c: Context, authToken: string): Promise<boolean> {
  if (!authToken) {
    return false;
  }
  const cookie = getCookie(c, COOKIE_NAME);
  if (!cookie) {
    return false;
  }
  const expected = await deriveCookieValue(authToken);
  return timingSafeEqual(cookie, expected);
}

export async function isApiAuthenticated(c: Context, authToken: string): Promise<boolean> {
  if (!authToken) {
    return false;
  }
  if (await isCookieAuthenticated(c, authToken)) {
    return true;
  }
  const authHeader = c.req.header("Authorization");
  if (!authHeader) {
    return false;
  }
  const match = /^Bearer\s+(.+)$/i.exec(authHeader.trim());
  if (!match) {
    return false;
  }
  return timingSafeEqual(match[1], authToken);
}
