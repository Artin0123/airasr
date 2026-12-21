import { useEffect, useRef, useState } from "preact/hooks";

interface TextToolbarProps {
  canRestore: boolean;
  canClear: boolean;
  copyText: string;
  onRestore: () => void;
  onClear: () => void;
}

const COPY_FEEDBACK_MS = 800;

export function TextToolbar({
  canRestore,
  canClear,
  copyText,
  onRestore,
  onClear,
}: TextToolbarProps) {
  const [copied, setCopied] = useState(false);
  const timerRef = useRef<number | null>(null);

  useEffect(() => {
    return () => {
      if (timerRef.current) window.clearTimeout(timerRef.current);
    };
  }, []);

  const handleCopy = async () => {
    if (!copyText || copied) return;
    try {
      await navigator.clipboard.writeText(copyText);
      setCopied(true);
      if (timerRef.current) window.clearTimeout(timerRef.current);
      timerRef.current = window.setTimeout(() => {
        setCopied(false);
        timerRef.current = null;
      }, COPY_FEEDBACK_MS);
    } catch {
      // 剪貼簿權限遭拒時靜默略過
    }
  };

  return (
    <div class="row">
      <button
        type="button"
        class="btn btn-ghost icon-btn"
        title="還原"
        aria-label="還原"
        disabled={!canRestore}
        onClick={onRestore}
      >
        <svg
          width="15"
          height="15"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          stroke-width="2"
          stroke-linecap="round"
          stroke-linejoin="round"
          aria-hidden="true"
        >
          <path d="M3 12a9 9 0 1 0 3-6.7L3 8" />
          <path d="M3 3v5h5" />
        </svg>
      </button>

      <button
        type="button"
        class="btn btn-ghost icon-btn"
        title="清空"
        aria-label="清空"
        disabled={!canClear}
        onClick={onClear}
      >
        <svg
          width="15"
          height="15"
          viewBox="0 0 24 24"
          fill="none"
          stroke="currentColor"
          stroke-width="2"
          stroke-linecap="round"
          stroke-linejoin="round"
          aria-hidden="true"
        >
          <path d="M3 6h18" />
          <path d="M19 6v14a2 2 0 0 1-2 2H7a2 2 0 0 1-2-2V6" />
          <path d="M8 6V4a2 2 0 0 1 2-2h4a2 2 0 0 1 2 2v2" />
        </svg>
      </button>

      <button
        type="button"
        class={`btn btn-ghost icon-btn${copied ? " copied" : ""}`}
        title={copied ? "已複製" : "複製"}
        aria-label={copied ? "已複製" : "複製"}
        disabled={!copyText || copied}
        onClick={handleCopy}
      >
        {copied ? (
          <svg
            width="15"
            height="15"
            viewBox="0 0 24 24"
            fill="none"
            stroke="currentColor"
            stroke-width="2.2"
            stroke-linecap="round"
            stroke-linejoin="round"
            aria-hidden="true"
          >
            <polyline points="20 6 9 17 4 12" />
          </svg>
        ) : (
          <svg
            width="15"
            height="15"
            viewBox="0 0 24 24"
            fill="none"
            stroke="currentColor"
            stroke-width="2"
            stroke-linecap="round"
            stroke-linejoin="round"
            aria-hidden="true"
          >
            <rect x="9" y="9" width="13" height="13" rx="2" ry="2" />
            <path d="M5 15H4a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h9a2 2 0 0 1 2 2v1" />
          </svg>
        )}
      </button>
    </div>
  );
}
