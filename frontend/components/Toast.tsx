export interface ToastState {
  message: string;
  kind: "info" | "success" | "error";
}

interface ToastProps {
  toast: ToastState | null;
}

export function Toast({ toast }: ToastProps) {
  if (!toast) return null;
  const cls =
    toast.kind === "error" ? "toast error" : toast.kind === "success" ? "toast success" : "toast";
  return (
    <div class={cls} role="status" aria-live="polite">
      {toast.message}
    </div>
  );
}
