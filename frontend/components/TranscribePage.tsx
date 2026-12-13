import { useEffect, useRef, useState } from "preact/hooks";
import type { Settings, SingleProvider } from "../../shared/types";
import { ApiError, polishTranscript, transcribeAudio } from "../api";
import {
  isDirectPassThroughFile,
  MicRecorder,
  offsetTimestampLines,
  prepareAudioChunks,
} from "../audio-wav";
import { Select } from "./Select";

const PROVIDER_OPTIONS = [
  { value: "groq", label: "groq" },
  { value: "google", label: "google" },
  { value: "mistral", label: "mistral" },
];

type InputMode = "mic" | "file";

interface TranscribePageProps {
  settings: Settings;
  onNotify: (message: string, kind?: "info" | "success" | "error") => void;
}

const LS_INPUT_MODE = "airasr_input_mode";
const LS_FILE_SOURCE = "airasr_file_source";
const LS_FILE_TIMESTAMPS = "airasr_file_timestamps";
const LS_USE_POLISH = "airasr_use_polish";
const LS_USE_VOCAB = "airasr_use_vocab";
const MAX_RECORD_SECONDS = 60;

function readStoredMode(): InputMode {
  return localStorage.getItem(LS_INPUT_MODE) === "file" ? "file" : "mic";
}

function readStoredProvider(): SingleProvider {
  const raw = localStorage.getItem(LS_FILE_SOURCE);
  if (raw === "groq" || raw === "google" || raw === "mistral") return raw;
  return "groq";
}

function formatClock(sec: number): string {
  const s = Math.max(0, Math.floor(sec));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
}

export function TranscribePage({ settings, onNotify }: TranscribePageProps) {
  const [inputMode, setInputMode] = useState<InputMode>(readStoredMode);
  const [usePolish, setUsePolish] = useState<boolean>(
    () => localStorage.getItem(LS_USE_POLISH) === "1",
  );
  const [useVocab, setUseVocab] = useState<boolean>(
    () => localStorage.getItem(LS_USE_VOCAB) === "1",
  );

  // 單次錄音狀態
  const [recState, setRecState] = useState<"idle" | "recording" | "processing">("idle");
  const [recSeconds, setRecSeconds] = useState(0);
  const [micLevel, setMicLevel] = useState(0);
  const [micTestState, setMicTestState] = useState<"idle" | "recording" | "playing">("idle");

  // 音檔轉寫狀態
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [dragOver, setDragOver] = useState(false);
  const [fileSource, setFileSource] = useState<SingleProvider>(readStoredProvider);
  const [useTimestamps, setUseTimestamps] = useState<boolean>(
    () => localStorage.getItem(LS_FILE_TIMESTAMPS) === "1",
  );
  const [fileRunning, setFileRunning] = useState(false);
  const [fileProgress, setFileProgress] = useState("");

  // 結果區
  const [resultText, setResultText] = useState("");
  const [originalText, setOriginalText] = useState("");

  const recorderRef = useRef<MicRecorder | null>(null);
  const timerRef = useRef<number | null>(null);
  const abortRef = useRef<AbortController | null>(null);
  const fileInputRef = useRef<HTMLInputElement | null>(null);
  const testAudioRef = useRef<HTMLAudioElement | null>(null);

  const busy = recState !== "idle" || micTestState !== "idle" || fileRunning;

  const clearTimer = () => {
    if (timerRef.current) {
      window.clearInterval(timerRef.current);
      timerRef.current = null;
    }
  };

  useEffect(() => {
    localStorage.setItem(LS_INPUT_MODE, inputMode);
    localStorage.setItem(LS_FILE_SOURCE, fileSource);
    localStorage.setItem(LS_FILE_TIMESTAMPS, useTimestamps ? "1" : "0");
    localStorage.setItem(LS_USE_POLISH, usePolish ? "1" : "0");
    localStorage.setItem(LS_USE_VOCAB, useVocab ? "1" : "0");
  }, [inputMode, fileSource, useTimestamps, usePolish, useVocab]);

  useEffect(() => {
    return () => {
      if (timerRef.current) window.clearInterval(timerRef.current);
      recorderRef.current?.cancel();
      abortRef.current?.abort();
      testAudioRef.current?.pause();
    };
  }, []);

  const setTranscriptOutput = (text: string) => {
    setOriginalText(text);
    setResultText(text);
  };

  const handleStopAndTranscribe = async () => {
    clearTimer();
    const recorder = recorderRef.current;
    if (!recorder) return;

    const provider = settings.activeSingle;
    if (!provider) {
      recorder.cancel();
      setRecState("idle");
      setMicLevel(0);
      setResultText("尚未設定單次轉寫來源，請先至「設定」頁選擇並儲存。");
      return;
    }

    setRecState("processing");
    setMicLevel(0);

    try {
      const wavBlob = await recorder.stop();
      const ctrl = new AbortController();
      abortRef.current = ctrl;

      const res = await transcribeAudio(
        wavBlob,
        "recording.wav",
        provider,
        false,
        useVocab,
        ctrl.signal,
      );

      let finalText = res.text;
      if (usePolish && finalText.trim()) {
        const polished = await polishTranscript(finalText, ctrl.signal);
        finalText = polished.text;
      }

      setTranscriptOutput(finalText);
      onNotify(`轉寫完成（${res.elapsed}s）`, "success");
    } catch (err) {
      if (err instanceof DOMException && err.name === "AbortError") {
        onNotify("已取消單次錄音轉寫");
      } else if (err instanceof ApiError) {
        setResultText(err.message);
      } else {
        setResultText("單次轉寫失敗，請檢查麥克風或網路連線");
      }
    } finally {
      abortRef.current = null;
      recorderRef.current = null;
      setRecState("idle");
    }
  };

  const handleStartRecording = async () => {
    if (busy) return;
    if (!settings.activeSingle) {
      setResultText("尚未設定單次轉寫來源，請先至「設定」頁選擇並儲存。");
      return;
    }

    const recorder = new MicRecorder();
    recorderRef.current = recorder;

    try {
      await recorder.start((rms) => {
        setMicLevel(Math.min(100, Math.round(rms * 360)));
      });
      setRecSeconds(0);
      setRecState("recording");

      const startedAt = Date.now();
      timerRef.current = window.setInterval(() => {
        const elapsed = Math.floor((Date.now() - startedAt) / 1000);
        setRecSeconds(elapsed);
        if (elapsed >= MAX_RECORD_SECONDS) {
          void handleStopAndTranscribe();
        }
      }, 200);
    } catch {
      recorder.cancel();
      recorderRef.current = null;
      setResultText("無法存取麥克風，請確認瀏覽器權限。");
    }
  };

  const handleCancelRecording = () => {
    clearTimer();
    abortRef.current?.abort();
    recorderRef.current?.cancel();
    recorderRef.current = null;
    setRecState("idle");
    setMicLevel(0);
    setRecSeconds(0);
  };

  const handleMicTest = async () => {
    if (busy) return;
    const recorder = new MicRecorder();
    recorderRef.current = recorder;

    try {
      setMicTestState("recording");
      await recorder.start((rms) => {
        setMicLevel(Math.min(100, Math.round(rms * 360)));
      });

      await new Promise((resolve) => setTimeout(resolve, 5000));
      const wavBlob = await recorder.stop();
      recorderRef.current = null;
      setMicLevel(0);

      const url = URL.createObjectURL(wavBlob);
      const audio = new Audio(url);
      testAudioRef.current = audio;
      setMicTestState("playing");

      const cleanup = () => {
        URL.revokeObjectURL(url);
        testAudioRef.current = null;
        setMicTestState("idle");
      };
      audio.addEventListener("ended", cleanup, { once: true });
      audio.addEventListener("error", cleanup, { once: true });
      await audio.play();
    } catch {
      recorder.cancel();
      recorderRef.current = null;
      setMicLevel(0);
      setMicTestState("idle");
      onNotify("麥克風測試失敗，請確認權限", "error");
    }
  };

  const handleSelectFile = (file: File | undefined) => {
    if (!file) return;
    setSelectedFile(file);
    setFileProgress("");
  };

  const handleFileTranscribe = async () => {
    if (!selectedFile || busy) return;

    const ctrl = new AbortController();
    abortRef.current = ctrl;
    setFileRunning(true);
    setFileProgress("準備音訊中...");

    try {
      const prepared = await prepareAudioChunks(selectedFile);
      const total = prepared.chunks.length;
      const outputs: string[] = [];

      for (let i = 0; i < total; i++) {
        if (ctrl.signal.aborted) break;
        const chunk = prepared.chunks[i];
        setFileProgress(total > 1 ? `轉寫中（${i + 1} / ${total}）` : "轉寫中...");

        const res = await transcribeAudio(
          chunk.blob,
          chunk.name,
          fileSource,
          useTimestamps,
          useVocab,
          ctrl.signal,
        );

        if (useTimestamps && res.lines.length > 0) {
          outputs.push(offsetTimestampLines(res.lines, chunk.offsetSeconds).join("\n"));
        } else if (res.text) {
          outputs.push(res.text);
        }
      }

      const finalText = outputs.filter(Boolean).join("\n");
      setTranscriptOutput(finalText);
      setFileProgress("已完成");
      onNotify("音檔轉寫完成", "success");
    } catch (err) {
      if (err instanceof DOMException && err.name === "AbortError") {
        setFileProgress("已取消");
      } else if (err instanceof ApiError) {
        setResultText(err.message);
        setFileProgress("失敗");
      } else {
        setResultText("音檔解碼或轉寫失敗，請確認檔案格式是否受瀏覽器支援。");
        setFileProgress("失敗");
      }
    } finally {
      abortRef.current = null;
      setFileRunning(false);
    }
  };

  const handleCopy = async () => {
    if (!resultText) return;
    try {
      await navigator.clipboard.writeText(resultText);
      onNotify("已複製到剪貼簿", "success");
    } catch {
      onNotify("複製失敗，請手動選取複製", "error");
    }
  };

  const dropHandlers = {
    onDragOver: (e: DragEvent) => {
      e.preventDefault();
      setDragOver(true);
    },
    onDragLeave: () => setDragOver(false),
    onDrop: (e: DragEvent) => {
      e.preventDefault();
      setDragOver(false);
      handleSelectFile(e.dataTransfer?.files[0]);
    },
  };

  const googleVariant = settings.sources.single.google.variant;
  const googleConflictHint =
    fileSource === "google" &&
    ((googleVariant === "smart" && (useTimestamps || useVocab)) ||
      (googleVariant === "verbatim" && useTimestamps && useVocab));

  return (
    <div class="page-stack">
      <section class="card">
        <div class="card-header">
          <div class="seg-group" role="tablist" aria-label="輸入方式">
            <button
              type="button"
              role="tab"
              aria-selected={inputMode === "mic"}
              class={`seg-btn${inputMode === "mic" ? " active" : ""}`}
              disabled={busy && inputMode !== "mic"}
              onClick={() => setInputMode("mic")}
            >
              錄音
            </button>
            <button
              type="button"
              role="tab"
              aria-selected={inputMode === "file"}
              class={`seg-btn${inputMode === "file" ? " active" : ""}`}
              disabled={busy && inputMode !== "file"}
              onClick={() => setInputMode("file")}
            >
              音檔
            </button>
          </div>

          {inputMode === "mic" ? (
            <div class="row">
              <span class="tag accent">{settings.activeSingle || "未設定"}</span>
              <button
                type="button"
                class="btn btn-ghost btn-sm"
                disabled={busy && micTestState === "idle"}
                onClick={handleMicTest}
              >
                {micTestState === "recording"
                  ? "測試中..."
                  : micTestState === "playing"
                    ? "回放中..."
                    : "測試麥克風"}
              </button>
            </div>
          ) : (
            <div class="row">{fileProgress && <span class="hint-text">{fileProgress}</span>}</div>
          )}
        </div>

        {inputMode === "mic" ? (
          <div class="input-panel">
            <div class="mic-meter-row">
              <span class="mono-clock">{formatClock(recSeconds)} / 1:00</span>
              <div class="meter-track" aria-hidden="true">
                <div class="meter-fill" style={`width: ${micLevel}%`} />
              </div>
            </div>

            <div class="panel-controls">
              <div class="check-group">
                <label class="switch-row">
                  <input
                    type="checkbox"
                    checked={usePolish}
                    disabled={busy}
                    onChange={(e) => setUsePolish(e.currentTarget.checked)}
                  />
                  文字潤飾
                </label>

                <label class="switch-row">
                  <input
                    type="checkbox"
                    checked={useVocab}
                    disabled={busy}
                    onChange={(e) => setUseVocab(e.currentTarget.checked)}
                  />
                  詞彙表
                </label>
              </div>

              <div class="row">
                {(recState === "recording" || recState === "processing") && (
                  <button type="button" class="btn" onClick={handleCancelRecording}>
                    取消
                  </button>
                )}

                {recState === "recording" ? (
                  <button type="button" class="btn btn-danger" onClick={handleStopAndTranscribe}>
                    停止並轉寫
                  </button>
                ) : (
                  <button
                    type="button"
                    class="btn btn-primary"
                    disabled={busy}
                    onClick={handleStartRecording}
                  >
                    {recState === "processing" ? "轉寫中..." : "開始錄音"}
                  </button>
                )}
              </div>
            </div>
          </div>
        ) : (
          <div class="input-panel">
            <input
              ref={fileInputRef}
              type="file"
              accept="audio/*"
              class="hidden"
              onChange={(e) => {
                const input = e.currentTarget;
                handleSelectFile(input.files?.[0]);
                input.value = "";
              }}
            />

            {selectedFile ? (
              <section
                aria-label="已選取音檔"
                class={`file-selected-bar${dragOver ? " dragover" : ""}`}
                {...dropHandlers}
              >
                <div class="file-meta">
                  <span class="file-name">{selectedFile.name}</span>
                  <span class="hint-text">
                    {(selectedFile.size / (1024 * 1024)).toFixed(2)} MB ·{" "}
                    {isDirectPassThroughFile(selectedFile) ? "原檔透傳" : "轉 WAV"}
                  </span>
                </div>
                <div class="row">
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    disabled={fileRunning}
                    onClick={() => fileInputRef.current?.click()}
                  >
                    更換
                  </button>
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    disabled={fileRunning}
                    onClick={() => {
                      setSelectedFile(null);
                      setFileProgress("");
                    }}
                  >
                    清除
                  </button>
                </div>
              </section>
            ) : (
              <button
                type="button"
                class={`dropzone${dragOver ? " dragover" : ""}`}
                onClick={() => fileInputRef.current?.click()}
                {...dropHandlers}
              >
                <span class="hint-text">點擊或拖曳音檔至此</span>
              </button>
            )}

            <div class="panel-controls">
              <div class="row">
                <div class="provider-select">
                  <Select
                    ariaLabel="音檔轉寫來源"
                    value={fileSource}
                    options={PROVIDER_OPTIONS}
                    disabled={fileRunning}
                    onChange={(val) => setFileSource(val as SingleProvider)}
                  />
                </div>

                <div class="check-group">
                  <label class="switch-row">
                    <input
                      type="checkbox"
                      checked={useTimestamps}
                      disabled={fileRunning}
                      onChange={(e) => setUseTimestamps(e.currentTarget.checked)}
                    />
                    時間戳
                  </label>

                  <label class="switch-row">
                    <input
                      type="checkbox"
                      checked={useVocab}
                      disabled={fileRunning}
                      onChange={(e) => setUseVocab(e.currentTarget.checked)}
                    />
                    詞彙表
                  </label>
                </div>
              </div>

              <div class="row">
                {fileRunning && (
                  <button
                    type="button"
                    class="btn btn-danger"
                    onClick={() => abortRef.current?.abort()}
                  >
                    取消
                  </button>
                )}
                <button
                  type="button"
                  class="btn btn-primary"
                  disabled={!selectedFile || busy}
                  onClick={handleFileTranscribe}
                >
                  {fileRunning ? "轉寫中..." : "開始轉寫"}
                </button>
              </div>
            </div>

            {googleConflictHint && (
              <div class="warn-box">
                Google 單次互斥：smart &gt; 時間戳 &gt; 詞彙，衝突項將自動略過。
              </div>
            )}
          </div>
        )}
      </section>

      <section class="card">
        <div class="card-header">
          <div class="row">
            <h2 class="card-title">轉寫結果</h2>
            {resultText && <span class="hint-text">{resultText.length} 字</span>}
          </div>
          <div class="row">
            <button
              type="button"
              class="btn btn-ghost btn-sm"
              disabled={resultText === originalText}
              onClick={() => setResultText(originalText)}
            >
              復原
            </button>
            <button
              type="button"
              class="btn btn-ghost btn-sm"
              disabled={!resultText}
              onClick={() => setResultText("")}
            >
              清空
            </button>
            <button type="button" class="btn btn-sm" disabled={!resultText} onClick={handleCopy}>
              複製
            </button>
          </div>
        </div>
        <textarea
          class="textarea result-textarea"
          rows={13}
          placeholder="轉寫內容會顯示在這裡..."
          value={resultText}
          onInput={(e) => setResultText(e.currentTarget.value)}
        />
      </section>
    </div>
  );
}
