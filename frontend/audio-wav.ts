const TARGET_SAMPLE_RATE = 16_000;
const DIRECT_MAX_BYTES = 18 * 1024 * 1024;
const DIRECT_EXTENSIONS = new Set([".mp3", ".wav", ".m4a", ".ogg", ".flac"]);
const CHUNK_SECONDS = 600;
const SEARCH_RADIUS_SECONDS = 60;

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

function findSilenceCutSample(samples: Float32Array, targetSample: number): number {
  const frameLen = Math.floor(TARGET_SAMPLE_RATE * 0.02); // 20 ms = 320 samples
  const windowFrames = 25; // 500 ms = 25 frames
  const radiusSamples = SEARCH_RADIUS_SECONDS * TARGET_SAMPLE_RATE;

  const startSample = Math.max(frameLen, targetSample - radiusSamples);
  const endSample = Math.min(samples.length - frameLen, targetSample + radiusSamples);
  if (endSample - startSample < frameLen * windowFrames) {
    return targetSample;
  }

  const numFrames = Math.floor((endSample - startSample) / frameLen);
  const frameEnergies = new Float32Array(numFrames);

  for (let f = 0; f < numFrames; f++) {
    const base = startSample + f * frameLen;
    let sumSq = 0;
    for (let i = 0; i < frameLen; i++) {
      const s = samples[base + i];
      sumSq += s * s;
    }
    frameEnergies[f] = sumSq / frameLen;
  }

  let bestWindowStart = 0;
  let lowestMaxEnergy = Number.POSITIVE_INFINITY;

  for (let w = 0; w <= numFrames - windowFrames; w++) {
    let maxInWindow = 0;
    for (let k = 0; k < windowFrames; k++) {
      if (frameEnergies[w + k] > maxInWindow) {
        maxInWindow = frameEnergies[w + k];
      }
    }
    if (maxInWindow < lowestMaxEnergy) {
      lowestMaxEnergy = maxInWindow;
      bestWindowStart = w;
    }
  }

  const bestCenterFrame = bestWindowStart + Math.floor(windowFrames / 2);
  return startSample + bestCenterFrame * frameLen;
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

  if (durationSeconds <= CHUNK_SECONDS) {
    return {
      chunks: [{ blob: encodeWav16kMono(mono16k), name: "audio.wav", offsetSeconds: 0 }],
      durationSeconds,
      direct: false,
    };
  }

  const numChunks = Math.ceil(durationSeconds / CHUNK_SECONDS);
  const cutPoints: number[] = [0];

  for (let i = 1; i < numChunks; i++) {
    const targetSample = Math.floor((i * mono16k.length) / numChunks);
    const cutSample = findSilenceCutSample(mono16k, targetSample);
    if (cutSample > cutPoints[cutPoints.length - 1] + TARGET_SAMPLE_RATE) {
      cutPoints.push(cutSample);
    }
  }
  cutPoints.push(mono16k.length);

  const chunks: AudioChunk[] = [];
  for (let i = 0; i < cutPoints.length - 1; i++) {
    const start = cutPoints[i];
    const end = cutPoints[i + 1];
    const slice = mono16k.subarray(start, end);
    chunks.push({
      blob: encodeWav16kMono(slice),
      name: `chunk-${i + 1}.wav`,
      offsetSeconds: start / TARGET_SAMPLE_RATE,
    });
  }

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

  async stop(): Promise<Blob> {
    const totalLength = this.buffers.reduce((acc, b) => acc + b.length, 0);
    const merged = new Float32Array(totalLength);
    let offset = 0;
    for (const buf of this.buffers) {
      merged.set(buf, offset);
      offset += buf.length;
    }

    this.cleanup();

    if (merged.length === 0) {
      return encodeWav16kMono(new Float32Array(0));
    }

    const tempBuffer = new AudioBuffer({
      length: merged.length,
      numberOfChannels: 1,
      sampleRate: this.sampleRate,
    });
    tempBuffer.copyToChannel(merged, 0);
    const mono16k = await resampleTo16kMono(tempBuffer);
    return encodeWav16kMono(mono16k);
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
