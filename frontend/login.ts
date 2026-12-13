const form = document.getElementById("login-form") as HTMLFormElement | null;
const tokenInput = document.getElementById("token") as HTMLInputElement | null;
const btn = document.getElementById("login-btn") as HTMLButtonElement | null;
const errorEl = document.getElementById("login-error");

form?.addEventListener("submit", async (e) => {
  e.preventDefault();
  if (!tokenInput || !btn || !errorEl) return;

  const token = tokenInput.value.trim();
  if (!token) {
    errorEl.textContent = "請輸入連線密碼";
    return;
  }

  btn.disabled = true;
  errorEl.textContent = "";

  try {
    const res = await fetch("/api/login", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ token }),
    });
    const data = (await res.json()) as { ok: boolean; message?: string };
    if (!res.ok || !data.ok) {
      errorEl.textContent = data.message ?? "密碼錯誤";
      btn.disabled = false;
      return;
    }
    window.location.href = "/";
  } catch {
    errorEl.textContent = "網路連線失敗，請稍後再試";
    btn.disabled = false;
  }
});
