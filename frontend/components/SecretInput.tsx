import { useState } from "preact/hooks";

interface SecretInputProps {
  id: string;
  value: string;
  onInput: (val: string) => void;
}

export function SecretInput({ id, value, onInput }: SecretInputProps) {
  const [visible, setVisible] = useState(false);
  const inputProps = {
    id,
    class: "input",
    value,
    onInput: (e: Event & { currentTarget: HTMLInputElement }) => onInput(e.currentTarget.value),
  };

  return (
    <div class="input-group">
      {visible ? <input type="text" {...inputProps} /> : <input type="password" {...inputProps} />}
      <button type="button" class="btn" onClick={() => setVisible((v) => !v)}>
        {visible ? "隱藏" : "顯示"}
      </button>
    </div>
  );
}
