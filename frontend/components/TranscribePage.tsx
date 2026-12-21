import { useEffect, useRef, useState } from "preact/hooks";
import type { Settings, SingleProvider } from "../../shared/types";
import { ApiError, polishTranscript, transcribeAudio } from "../api";
import {
  isDirectPassThroughFile,
  MIN_RECORD_PEAK,
  MIN_RECORD_SECONDS,
  MicRecorder,
  offsetTimestampLines,
  prepareAudioChunks,
  rmsToMeterPercent,
} from "../audio-wav";
import { Select } from "./Select";
import { TextToolbar } from "./TextToolbar";

const PROVIDER_OPTIONS = [
  { value: "groq", label: "groq" },
  { value: "google", label: "google" },
  { value: "mistral", label: "mistral" },
];

interface TranscribePageProps {
  settings: Settings;
}

const LS_SOURCE = "airasr_source";
const LS_FILE_TIMESTAMPS = "airasr_file_timestamps";
const LS_USE_POLISH = "airasr_use_polish";
const LS_USE_VOCAB = "airasr_use_vocab";
const MAX_RECORD_SECONDS = 60;
const MIC_TEST_SECONDS = 5;
// 實際錄音比顯示上限多跑 0.5 秒，讓精確 floor 在上限秒數（0:05 / 1:00）自然停留 0.5 秒
const TAIL_SECONDS = 0.5;

function clampDisplaySeconds(elapsedSeconds: number, maxSeconds: number): number {
  return Math.min(Math.max(0, Math.floor(elapsedSeconds)), maxSeconds);
}

function formatElapsed(ms: number): string {
  if (ms < 1000) return `${Math.round(ms)}ms`;
  return `${(ms / 1000).toFixed(2)}s`;
}

function isSingleProvider(value: string | null | undefined): value is SingleProvider {
  return value === "groq" || value === "google" || value === "mistral";
}

function readStoredProvider(): SingleProvider {
  const raw = localStorage.getItem(LS_SOURCE);
  if (isSingleProvider(raw)) return raw;
  return "groq";
}

function formatClock(sec: number): string {
  const s = Math.max(0, Math.floor(sec));
  return `${Math.floor(s / 60)}:${String(s % 60).padStart(2, "0")}`;
}

export function TranscribePage({ settings }: TranscribePageProps) {
  const [source, setSource] = useState<SingleProvider>(readStoredProvider);
  const [usePolish, setUsePolish] = useState<boolean>(
    () => localStorage.getItem(LS_USE_POLISH) === "1",
  );
  const [useVocab, setUseVocab] = useState<boolean>(
    () => localStorage.getItem(LS_USE_VOCAB) === "1",
  );
  const [useTimestamps, setUseTimestamps] = useState<boolean>(
    () => localStorage.getItem(LS_FILE_TIMESTAMPS) === "1",
  );

  // 單次錄音狀態
  const [recState, setRecState] = useState<"idle" | "starting" | "recording" | "processing">(
    "idle",
  );
  const [recSeconds, setRecSeconds] = useState(0);
  const [micLevel, setMicLevel] = useState(0);
  const [micTestState, setMicTestState] = useState<"idle" | "recording" | "playing">("idle");

  // 音檔轉寫狀態
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [dragOver, setDragOver] = useState(false);
  const [fileRunning, setFileRunning] = useState(false);
  const [fileProgress, setFileProgress] = useState("");

  // 結果區
  const [resultText, setResultText] = useState("");
  const [originalText, setOriginalText] = useState("");
  const [lastElapsedMs, setLastElapsedMs] = useState<number | null>(null);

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
    localStorage.setItem(LS_SOURCE, source);
    localStorage.setItem(LS_FILE_TIMESTAMPS, useTimestamps ? "1" : "0");
    localStorage.setItem(LS_USE_POLISH, usePolish ? "1" : "0");
    localStorage.setItem(LS_USE_VOCAB, useVocab ? "1" : "0");
  }, [source, useTimestamps, usePolish, useVocab]);

  useEffect(() => {
    return () => {
      if (timerRef.current) window.clearInterval(timerRef.current);
      recorderRef.current?.cancel();
      recorderRef.current = null;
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

    setRecState("processing");
    setMicLevel(0);
    setRecSeconds(0);

    try {
      const recorded = await recorder.stop();
      const sourceCfg = settings.sources.single[source];
      if (!sourceCfg.endpoint.trim() || !sourceCfg.key.trim() || !sourceCfg.model.trim()) {
        setLastElapsedMs(null);
        setResultText(`尚未完整設定 ${source} 轉寫來源`);
        return;
      }
      if (recorded.durationSeconds < MIN_RECORD_SECONDS) {
        setLastElapsedMs(null);
        setResultText("錄音時間過短，未送出轉寫");
        return;
      }
      if (recorded.peak < MIN_RECORD_PEAK) {
        setLastElapsedMs(null);
        setResultText("未偵測到聲音，未送出轉寫");
        return;
      }

      const startedAt = Date.now();
      const ctrl = new AbortController();
      abortRef.current = ctrl;

      const res = await transcribeAudio(
        recorded.blob,
        "recording.wav",
        source,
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
      setLastElapsedMs(Date.now() - startedAt);
    } catch (err) {
      setLastElapsedMs(null);
      if (err instanceof DOMException && err.name === "AbortError") {
        // 使用者主動取消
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

    const recorder = new MicRecorder();
    recorderRef.current = recorder;
    setRecState("starting");

    try {
      await recorder.start((rms) => {
        setMicLevel(rmsToMeterPercent(rms));
      });
      if (recorderRef.current !== recorder) {
        recorder.cancel();
        return;
      }
      setRecSeconds(0);
      setRecState("recording");

      const startedAt = Date.now();
      timerRef.current = window.setInterval(() => {
        const elapsedSec = (Date.now() - startedAt) / 1000;
        setRecSeconds(clampDisplaySeconds(elapsedSec, MAX_RECORD_SECONDS));
        if (elapsedSec >= MAX_RECORD_SECONDS + TAIL_SECONDS) {
          void handleStopAndTranscribe();
        }
      }, 100);
    } catch {
      recorder.cancel();
      recorderRef.current = null;
      setRecState("idle");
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
      setRecSeconds(0);
      setMicTestState("recording");
      await recorder.start((rms) => {
        setMicLevel(rmsToMeterPercent(rms));
      });
      if (recorderRef.current !== recorder) {
        recorder.cancel();
        return;
      }

      const startedAt = Date.now();
      timerRef.current = window.setInterval(() => {
        const elapsedSec = (Date.now() - startedAt) / 1000;
        setRecSeconds(clampDisplaySeconds(elapsedSec, MIC_TEST_SECONDS));
      }, 100);

      await new Promise((resolve) => setTimeout(resolve, (MIC_TEST_SECONDS + TAIL_SECONDS) * 1000));
      clearTimer();
      if (recorderRef.current !== recorder) return;
      const { blob: wavBlob } = await recorder.stop();
      recorderRef.current = null;
      setMicLevel(0);
      setRecSeconds(0);

      const url = URL.createObjectURL(wavBlob);
      const audio = new Audio(url);
      testAudioRef.current = audio;
      setMicTestState("playing");

      const cleanup = () => {
        clearTimer();
        URL.revokeObjectURL(url);
        testAudioRef.current = null;
        setRecSeconds(0);
        setMicTestState("idle");
      };
      audio.addEventListener("ended", cleanup, { once: true });
      audio.addEventListener("error", cleanup, { once: true });
      await audio.play();
      timerRef.current = window.setInterval(() => {
        setRecSeconds(clampDisplaySeconds(audio.currentTime, MIC_TEST_SECONDS));
      }, 100);
    } catch {
      clearTimer();
      recorder.cancel();
      recorderRef.current = null;
      setMicLevel(0);
      setRecSeconds(0);
      setMicTestState("idle");
      setLastElapsedMs(null);
      setResultText("麥克風測試失敗，請確認權限");
    }
  };

  const handleSelectFile = (file: File | undefined) => {
    if (!file) return;
    setSelectedFile(file);
    setFileProgress("");
  };

  const handleFileTranscribe = async () => {
    if (!selectedFile || busy) return;

    const startedAt = Date.now();
    const ctrl = new AbortController();
    abortRef.current = ctrl;
    setFileRunning(true);
    setLastElapsedMs(null);
    setFileProgress("準備音訊中...");

    const outputs: string[] = [];
    try {
      const prepared = await prepareAudioChunks(selectedFile);
      const total = prepared.chunks.length;

      for (let i = 0; i < total; i++) {
        if (ctrl.signal.aborted) break;
        const chunk = prepared.chunks[i];
        setFileProgress(total > 1 ? `轉寫中（${i + 1} / ${total}）` : "轉寫中...");

        const res = await transcribeAudio(
          chunk.blob,
          chunk.name,
          source,
          useTimestamps,
          useVocab,
          ctrl.signal,
        );

        if (useTimestamps && res.lines.length > 0) {
          outputs.push(offsetTimestampLines(res.lines, chunk.offsetSeconds).join("\n"));
        } else if (res.text) {
          outputs.push(res.text);
        }

        // 每完成一塊即追加顯示至結果框，避免後續中斷時遺失已完成內容
        setTranscriptOutput(outputs.filter(Boolean).join("\n"));
      }

      setFileProgress("已完成");
      setLastElapsedMs(Date.now() - startedAt);
    } catch (err) {
      setLastElapsedMs(null);
      if (err instanceof DOMException && err.name === "AbortError") {
        setFileProgress("已取消");
      } else if (err instanceof ApiError) {
        setResultText(
          outputs.length === 0
            ? err.message
            : `${outputs.filter(Boolean).join("\n")}\n\n${err.message}`,
        );
        setFileProgress("失敗");
      } else {
        const msg = "音檔解碼或轉寫失敗，請確認檔案格式是否受瀏覽器支援。";
        setResultText(
          outputs.length === 0 ? msg : `${outputs.filter(Boolean).join("\n")}\n\n${msg}`,
        );
        setFileProgress("失敗");
      }
    } finally {
      abortRef.current = null;
      setFileRunning(false);
    }
  };

  const dropHandlers = {
    onDragOver: (e: DragEvent) => {
      e.preventDefault();
      if (busy) return;
      setDragOver(true);
    },
    onDragLeave: () => setDragOver(false),
    onDrop: (e: DragEvent) => {
      e.preventDefault();
      setDragOver(false);
      if (busy) return;
      handleSelectFile(e.dataTransfer?.files[0]);
    },
  };

  const googleVariant = settings.sources.single.google.variant;
  const googleConflictHint =
    source === "google" &&
    ((googleVariant === "smart" && useTimestamps) ||
      (googleVariant === "verbatim" && useTimestamps && useVocab));

  return (
    <div class="page-stack">
      <section class="card">
        <div class="card-header">
          <div class="row">
            <div class="provider-select">
              <Select
                ariaLabel="轉寫來源"
                value={source}
                options={PROVIDER_OPTIONS}
                disabled={busy}
                onChange={(val) => setSource(val as SingleProvider)}
              />
            </div>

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
        </div>

        <div class="transcribe-grid">
          <div class="input-box">
            <div class="input-box-header">
              <span class="input-box-title">錄音</span>
              <button
                type="button"
                class="btn btn-ghost btn-sm mic-test-btn"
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

            <div class="mic-meter-row">
              <span class="mono-clock">
                {formatClock(recSeconds)} /{" "}
                {formatClock(micTestState !== "idle" ? MIC_TEST_SECONDS : MAX_RECORD_SECONDS)}
              </span>
              <div class="meter-track" aria-hidden="true">
                <div class="meter-fill" style={`width: ${micLevel}%`} />
              </div>
            </div>

            <div class="input-box-footer">
              <label class="switch-row">
                <input
                  type="checkbox"
                  checked={usePolish}
                  disabled={busy}
                  onChange={(e) => setUsePolish(e.currentTarget.checked)}
                />
                文字潤飾
              </label>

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

          <div class="input-box">
            <div class="input-box-header">
              <span class="input-box-title">音檔</span>
              {fileProgress && <span class="hint-text">{fileProgress}</span>}
            </div>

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
                  <span class="file-name" title={selectedFile.name}>
                    {selectedFile.name}
                  </span>
                  <span class="hint-text">
                    {(selectedFile.size / (1024 * 1024)).toFixed(2)} MB ·{" "}
                    {isDirectPassThroughFile(selectedFile) ? "原檔透傳" : "轉 WAV"}
                  </span>
                </div>
                <div class="row">
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    disabled={busy}
                    onClick={() => fileInputRef.current?.click()}
                  >
                    更換
                  </button>
                  <button
                    type="button"
                    class="btn btn-ghost btn-sm"
                    disabled={busy}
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
                disabled={busy}
                onClick={() => fileInputRef.current?.click()}
                {...dropHandlers}
              >
                <span class="hint-text">點擊或拖曳音檔至此</span>
              </button>
            )}

            <div class="input-box-footer">
              <label class="switch-row">
                <input
                  type="checkbox"
                  checked={useTimestamps}
                  disabled={busy}
                  onChange={(e) => setUseTimestamps(e.currentTarget.checked)}
                />
                時間戳
              </label>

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
          </div>
        </div>

        {googleConflictHint && (
          <div class="warn-box transcribe-warn">
            Google 單次互斥：smart &gt; 時間戳 &gt; 詞彙，衝突項將自動略過。
          </div>
        )}
      </section>

      <section class="card">
        <div class="card-header">
          <div class="row result-title-row">
            <h2 class="card-title">轉寫結果</h2>
            {lastElapsedMs !== null && (
              <span class="result-meta">{formatElapsed(lastElapsedMs)}</span>
            )}
          </div>
          <div class="row result-actions">
            {resultText && <span class="result-meta">{resultText.length} 字</span>}
            <TextToolbar
              canRestore={resultText !== originalText}
              canClear={Boolean(resultText)}
              copyText={resultText}
              onRestore={() => setResultText(originalText)}
              onClear={() => {
                setResultText("");
                setLastElapsedMs(null);
              }}
            />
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
