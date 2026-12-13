import assert from "node:assert/strict";
import test from "node:test";
import {
  encodeWav16kMono,
  isDirectPassThroughFile,
  offsetTimestampLines,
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

test("isDirectPassThroughFile checks extension and 18 MB threshold", () => {
  const smallMp3 = new File([new Uint8Array(100)], "clip.mp3", { type: "audio/mpeg" });
  const smallWebm = new File([new Uint8Array(100)], "clip.webm", { type: "audio/webm" });
  const largeMp3 = { name: "big.mp3", size: 19 * 1024 * 1024 } as File;

  assert.equal(isDirectPassThroughFile(smallMp3), true);
  assert.equal(isDirectPassThroughFile(smallWebm), false);
  assert.equal(isDirectPassThroughFile(largeMp3), false);
});
