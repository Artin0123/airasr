const TARGET_SAMPLE_RATE = 16_000;
const DIRECT_MAX_BYTES = 12 * 1024 * 1024;
const DIRECT_EXTENSIONS = new Set([".mp3", ".wav", ".m4a", ".ogg", ".flac"]);
const MAX_CHUNK_SECONDS = 360;
const SEARCH_SECONDS = 60;
const FRAME_MS = 20;
const QUIET_WINDOWS_MS = [500, 300, 150] as const;
const QUIET_DB = -40;
const FLOOR_DB = -100;

export function getFileExtension(name: string): string {
  const idx = name.lastIndexOf(".");
  return idx >= 0 ? name.slice(idx).toLowerCase() : "";
}

export function isDirectPassThroughFile(file: File): boolean {
  return file.size < DIRECT_MAX_BYTES && DIRECT_EXTENSIONS.has(getFileExtension(file.name));
}

export function encodeWav16kMono(samples: Float32Array, sampleRate = TARGET_SAMPLE_RATE): Blob {
  const numSamples = samples.length;
  const buffer = new ArrayBuffer(44 + numSamples * 2);
  const view = new DataView(buffer);

  const writeAscii = (offset: number, str: string) => {
    for (let i = 0; i < str.length; i++) {
      view.setUint8(offset + i, str.charCodeAt(i));
    }
  };

  writeAscii(0, "RIFF");
  view.setUint32(4, 36 + numSamples * 2, true);
  writeAscii(8, "WAVE");
  writeAscii(12, "fmt ");
  view.setUint32(16, 16, true); // PCM chunk size
  view.setUint16(20, 1, true); // PCM format
  view.setUint16(22, 1, true); // mono
  view.setUint32(24, sampleRate, true);
  view.setUint32(28, sampleRate * 2, true); // byte rate
  view.setUint16(32, 2, true); // block align
  view.setUint16(34, 16, true); // bits per sample
  writeAscii(36, "data");
  view.setUint32(40, numSamples * 2, true);

  let offset = 44;
  for (let i = 0; i < numSamples; i++) {
    const clamped = Math.max(-1, Math.min(1, samples[i]));
    view.setInt16(offset, clamped < 0 ? clamped * 0x8000 : clamped * 0x7fff, true);
    offset += 2;
  }

  return new Blob([buffer], { type: "audio/wav" });
}

export async function resampleTo16kMono(audioBuffer: AudioBuffer): Promise<Float32Array> {
  const length = Math.max(1, Math.ceil(audioBuffer.duration * TARGET_SAMPLE_RATE));
  const offline = new OfflineAudioContext(1, length, TARGET_SAMPLE_RATE);
  const source = offline.createBufferSource();
  source.buffer = audioBuffer;
  source.connect(offline.destination);
  source.start(0);
  const rendered = await offline.startRendering();
  return rendered.getChannelData(0);
}

function computeFrameDb(
  samples: Float32Array,
  startSample: number,
  frameCount: number,
  frameSamples: number,
): number[] {
  const values = new Array<number>(frameCount);
  for (let f = 0; f < frameCount; f++) {
    const base = startSample + f * frameSamples;
    let sumSq = 0;
    for (let i = 0; i < frameSamples; i++) {
      const s = samples[base + i];
      sumSq += s * s;
    }
    const rms = Math.sqrt(sumSq / frameSamples);
    values[f] = rms > 0 ? 20 * Math.log10(rms) : FLOOR_DB;
  }
  return values;
}

function slidingMax(values: number[], width: number): number[] {
  const queue: number[] = [];
  let head = 0;
  const result: number[] = [];
  for (let i = 0; i < values.length; i++) {
    while (queue.length > head && values[queue[queue.length - 1]] <= values[i]) {
      queue.pop();
    }
    queue.push(i);
    if (queue[head] <= i - width) {
      head++;
    }
    if (i >= width - 1) {
      result.push(values[queue[head]]);
    }
  }
  return result;
}

function findQuietCut(
  samples: Float32Array,
  target: number,
  sampleRate: number,
  earliest: number,
  latest: number,
): number {
  const lo = Math.max(Math.floor(earliest), Math.floor(target - SEARCH_SECONDS * sampleRate), 0);
  const hi = Math.min(Math.floor(target), Math.floor(latest), samples.length);
  if (hi <= lo) return target;

  const frameSamples = Math.max(1, Math.floor((sampleRate * FRAME_MS) / 1000));
  const frameCount = Math.floor((hi - lo) / frameSamples);
  if (frameCount <= 0) return target;

  const db = computeFrameDb(samples, lo, frameCount, frameSamples);
  for (const windowMs of QUIET_WINDOWS_MS) {
    const windowFrames = Math.max(1, Math.floor(windowMs / FRAME_MS));
    if (db.length < windowFrames) continue;
    const scores = slidingMax(db, windowFrames);
    let bestIdx = 0;
    let bestScore = scores[0];
    for (let i = 1; i < scores.length; i++) {
      // 同分時選較後面的切點，讓各塊更接近等分目標位置
      if (scores[i] <= bestScore) {
        bestScore = scores[i];
        bestIdx = i;
      }
    }
    if (bestScore <= QUIET_DB) {
      return lo + (bestIdx + windowFrames / 2) * frameSamples;
    }
  }
  return target;
}

export interface SampleRange {
  startSample: number;
  endSample: number;
}

export function splitSamplesToRanges(
  samples: Float32Array,
  sampleRate = TARGET_SAMPLE_RATE,
  maxChunkSeconds = MAX_CHUNK_SECONDS,
): SampleRange[] {
  if (samples.length === 0) return [];
  const maxChunkSamples = Math.max(1, Math.floor(maxChunkSeconds * sampleRate));
  const count = Math.ceil(samples.length / maxChunkSamples);
  if (count <= 1) {
    return [{ startSample: 0, endSample: samples.length }];
  }

  const cuts: number[] = [0];
  for (let index = 1; index < count; index++) {
    const prevCut = cuts[cuts.length - 1];
    const remainingChunks = count - index + 1;
    // 動態重新等分剩餘長度，確保每一塊皆不超過 maxChunkSeconds
    const target = prevCut + (samples.length - prevCut) / remainingChunks;
    const remaining = count - index;
    const earliest = Math.max(prevCut + 1, samples.length - remaining * maxChunkSamples);
    const latest = Math.min(samples.length - remaining, prevCut + maxChunkSamples);
    const cut = findQuietCut(samples, target, sampleRate, earliest, latest);
    cuts.push(Math.max(prevCut + 1, Math.min(Math.round(cut), latest)));
  }
  cuts.push(samples.length);

  const ranges: SampleRange[] = [];
  for (let i = 0; i < cuts.length - 1; i++) {
    ranges.push({ startSample: cuts[i], endSample: cuts[i + 1] });
  }
  return ranges;
}

export interface AudioChunk {
  blob: Blob;
  name: string;
  offsetSeconds: number;
}

export async function prepareAudioChunks(file: File): Promise<{
  chunks: AudioChunk[];
  durationSeconds: number | null;
  direct: boolean;
}> {
  if (isDirectPassThroughFile(file)) {
    return {
      chunks: [{ blob: file, name: file.name, offsetSeconds: 0 }],
      durationSeconds: null,
      direct: true,
    };
  }

  const arrayBuffer = await file.arrayBuffer();
  const ctx = new AudioContext();
  let decoded: AudioBuffer;
  try {
    decoded = await ctx.decodeAudioData(arrayBuffer);
  } finally {
    await ctx.close();
  }

  const durationSeconds = decoded.duration;
  const mono16k = await resampleTo16kMono(decoded);
  const ranges = splitSamplesToRanges(mono16k, TARGET_SAMPLE_RATE, MAX_CHUNK_SECONDS);

  if (ranges.length <= 1) {
    return {
      chunks: [{ blob: encodeWav16kMono(mono16k), name: "audio.wav", offsetSeconds: 0 }],
      durationSeconds,
      direct: false,
    };
  }

  const chunks: AudioChunk[] = ranges.map((range, i) => ({
    blob: encodeWav16kMono(mono16k.subarray(range.startSample, range.endSample)),
    name: `chunk-${i + 1}.wav`,
    offsetSeconds: range.startSample / TARGET_SAMPLE_RATE,
  }));

  return { chunks, durationSeconds, direct: false };
}

export function offsetTimestampLines(lines: string[], offsetSeconds: number): string[] {
  if (offsetSeconds <= 0) return lines;
  const add = Math.floor(offsetSeconds);
  return lines.map((line) =>
    line.replace(/^\[(\d+):(\d{2})\]/, (_m, minStr: string, secStr: string) => {
      const total = Number.parseInt(minStr, 10) * 60 + Number.parseInt(secStr, 10) + add;
      const m = Math.floor(total / 60);
      const s = total % 60;
      return `[${m}:${String(s).padStart(2, "0")}]`;
    }),
  );
}

export const MIN_RECORD_SECONDS = 1.0;
export const MIN_RECORD_PEAK = 0.001; // -60 dBFS

export interface RecordedAudio {
  blob: Blob;
  durationSeconds: number;
  peak: number;
}

export function rmsToMeterPercent(rms: number): number {
  if (!Number.isFinite(rms) || rms <= 0.001) return 0;
  const db = 20 * Math.log10(rms);
  const normalized = (db + 52) / 42; // -52 dB .. -10 dB -> 0% .. 100%
  return Math.max(0, Math.min(100, Math.round(normalized * 100)));
}

export class MicRecorder {
  private stream: MediaStream | null = null;
  private ctx: AudioContext | null = null;
  private processor: ScriptProcessorNode | null = null;
  private source: MediaStreamAudioSourceNode | null = null;
  private muteGain: GainNode | null = null;
  private buffers: Float32Array[] = [];
  private sampleRate = 48_000;

  async start(onLevel?: (rms: number) => void): Promise<void> {
    this.stream = await navigator.mediaDevices.getUserMedia({ audio: true });
    this.ctx = new AudioContext();
    this.sampleRate = this.ctx.sampleRate;
    this.buffers = [];

    this.source = this.ctx.createMediaStreamSource(this.stream);
    this.processor = this.ctx.createScriptProcessor(4096, 1, 1);

    this.processor.onaudioprocess = (e) => {
      const input = e.inputBuffer.getChannelData(0);
      this.buffers.push(new Float32Array(input));
      if (onLevel) {
        let sum = 0;
        for (let i = 0; i < input.length; i++) {
          sum += input[i] * input[i];
        }
        onLevel(Math.sqrt(sum / input.length));
      }
    };

    this.muteGain = this.ctx.createGain();
    this.muteGain.gain.value = 0;

    this.source.connect(this.processor);
    this.processor.connect(this.muteGain);
    this.muteGain.connect(this.ctx.destination);
  }

  async stop(): Promise<RecordedAudio> {
    const totalLength = this.buffers.reduce((acc, b) => acc + b.length, 0);
    const merged = new Float32Array(totalLength);
    let offset = 0;
    for (const buf of this.buffers) {
      merged.set(buf, offset);
      offset += buf.length;
    }

    this.cleanup();

    if (merged.length === 0) {
      return {
        blob: encodeWav16kMono(new Float32Array(0)),
        durationSeconds: 0,
        peak: 0,
      };
    }

    const tempBuffer = new AudioBuffer({
      length: merged.length,
      numberOfChannels: 1,
      sampleRate: this.sampleRate,
    });
    tempBuffer.copyToChannel(merged, 0);
    const mono16k = await resampleTo16kMono(tempBuffer);

    let peak = 0;
    for (let i = 0; i < mono16k.length; i++) {
      const abs = Math.abs(mono16k[i]);
      if (abs > peak) peak = abs;
    }

    return {
      blob: encodeWav16kMono(mono16k),
      durationSeconds: mono16k.length / TARGET_SAMPLE_RATE,
      peak,
    };
  }

  cancel(): void {
    this.buffers = [];
    this.cleanup();
  }

  private cleanup(): void {
    if (this.processor) {
      this.processor.disconnect();
      this.processor.onaudioprocess = null;
      this.processor = null;
    }
    if (this.muteGain) {
      this.muteGain.disconnect();
      this.muteGain = null;
    }
    if (this.source) {
      this.source.disconnect();
      this.source = null;
    }
    if (this.ctx) {
      void this.ctx.close();
      this.ctx = null;
    }
    if (this.stream) {
      for (const track of this.stream.getTracks()) {
        track.stop();
      }
      this.stream = null;
    }
  }
}
