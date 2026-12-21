import { useState } from "preact/hooks";

interface SecretInputProps {
  id: string;
  value: string;
  placeholder?: string;
  onInput: (val: string) => void;
}

export function SecretInput({ id, value, placeholder, onInput }: SecretInputProps) {
  const [visible, setVisible] = useState(false);
  const inputProps = {
    id,
    class: "input secret-input",
    value,
    placeholder,
    onInput: (e: Event & { currentTarget: HTMLInputElement }) => onInput(e.currentTarget.value),
  };

  return (
    <div class="secret-input-wrap">
      {visible ? <input type="text" {...inputProps} /> : <input type="password" {...inputProps} />}
      <button
        type="button"
        class="secret-toggle"
        aria-label={visible ? "隱藏金鑰" : "顯示金鑰"}
        title={visible ? "隱藏" : "顯示"}
        onClick={() => setVisible((v) => !v)}
      >
        {visible ? (
          <svg
            width="17"
            height="17"
            viewBox="0 0 24 24"
            fill="none"
            stroke="currentColor"
            stroke-width="1.8"
            stroke-linecap="round"
            stroke-linejoin="round"
            aria-hidden="true"
          >
            <path d="M17.94 17.94A10.07 10.07 0 0 1 12 20c-7 0-11-8-11-8a18.45 18.45 0 0 1 5.06-5.94" />
            <path d="M9.9 4.24A9.12 9.12 0 0 1 12 4c7 0 11 8 11 8a18.5 18.5 0 0 1-2.16 3.19" />
            <path d="M14.12 14.12a3 3 0 1 1-4.24-4.24" />
            <line x1="1" y1="1" x2="23" y2="23" />
          </svg>
        ) : (
          <svg
            width="17"
            height="17"
            viewBox="0 0 24 24"
            fill="none"
            stroke="currentColor"
            stroke-width="1.8"
            stroke-linecap="round"
            stroke-linejoin="round"
            aria-hidden="true"
          >
            <path d="M1 12s4-8 11-8 11 8 11 8-4 8-11 8-11-8-11-8z" />
            <circle cx="12" cy="12" r="3" />
          </svg>
        )}
      </button>
    </div>
  );
}
