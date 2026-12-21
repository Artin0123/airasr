import assert from "node:assert/strict";
import test from "node:test";
import {
  encodeWav16kMono,
  isDirectPassThroughFile,
  offsetTimestampLines,
  rmsToMeterPercent,
  splitSamplesToRanges,
} from "../frontend/audio-wav.ts";

test("encodeWav16kMono writes valid 44-byte RIFF/WAVE PCM16 header", async () => {
  const samples = new Float32Array([0, 0.5, -0.5, 1, -1]);
  const blob = encodeWav16kMono(samples, 16_000);
  assert.equal(blob.type, "audio/wav");
  assert.equal(blob.size, 44 + samples.length * 2);

  const buf = await blob.arrayBuffer();
  const view = new DataView(buf);
  const ascii = (offset: number, len: number) =>
    String.fromCharCode(...new Uint8Array(buf, offset, len));

  assert.equal(ascii(0, 4), "RIFF");
  assert.equal(ascii(8, 4), "WAVE");
  assert.equal(view.getUint16(22, true), 1);
  assert.equal(view.getUint32(24, true), 16_000);
  assert.equal(view.getUint16(34, true), 16);
  assert.equal(view.getUint32(40, true), samples.length * 2);
});

test("offsetTimestampLines shifts [m:ss] timestamps continuously across chunks", () => {
  const input = ["[0:00] 第一句", "[1:05] 第二句"];
  assert.deepEqual(offsetTimestampLines(input, 0), input);
  assert.deepEqual(offsetTimestampLines(input, 600), ["[10:00] 第一句", "[11:05] 第二句"]);
});

test("isDirectPassThroughFile checks extension and 12 MB threshold", () => {
  const smallMp3 = new File([new Uint8Array(100)], "clip.mp3", { type: "audio/mpeg" });
  const smallWebm = new File([new Uint8Array(100)], "clip.webm", { type: "audio/webm" });
  const largeMp3 = { name: "big.mp3", size: 13 * 1024 * 1024 } as File;

  assert.equal(isDirectPassThroughFile(smallMp3), true);
  assert.equal(isDirectPassThroughFile(smallWebm), false);
  assert.equal(isDirectPassThroughFile(largeMp3), false);
});

test("splitSamplesToRanges respects maxChunkSeconds and cuts inside quiet gap", () => {
  const rate = 1000;
  // 25 秒全音量音訊，但在 9.0s..9.6s 放一段 600ms 靜音（maxChunkSeconds=10 -> 3 塊，目標 ~8.33s / 9.3s）
  const samples = new Float32Array(25 * rate).fill(0.5);
  for (let i = 7.5 * rate; i < 8.1 * rate; i++) {
    samples[i] = 0;
  }

  const ranges = splitSamplesToRanges(samples, rate, 10);
  assert.equal(ranges.length, 3);
  assert.equal(ranges[0].startSample, 0);
  assert.equal(ranges[ranges.length - 1].endSample, samples.length);

  // 第一刀應落在 7.5s..8.1s 的靜音中心（約 7.8s）
  assert.ok(
    ranges[0].endSample >= 7.6 * rate && ranges[0].endSample <= 8.0 * rate,
    `expected first cut inside silence gap, got ${ranges[0].endSample}`,
  );

  // 每一塊皆嚴格不超過 10 秒，且首尾相連
  for (let i = 0; i < ranges.length; i++) {
    const len = ranges[i].endSample - ranges[i].startSample;
    assert.ok(len <= 10 * rate, `chunk ${i} exceeded maxChunkSeconds: ${len}`);
    if (i > 0) {
      assert.equal(ranges[i].startSample, ranges[i - 1].endSample);
    }
  }
});

test("rmsToMeterPercent maps silence to 0 and normal speech to visible range", () => {
  assert.equal(rmsToMeterPercent(0), 0);
  assert.equal(rmsToMeterPercent(0.0008), 0);
  assert.ok(rmsToMeterPercent(0.05) >= 55 && rmsToMeterPercent(0.05) <= 70);
  assert.ok(rmsToMeterPercent(0.1) >= 70 && rmsToMeterPercent(0.1) <= 85);
  assert.equal(rmsToMeterPercent(0.5), 100);
});
