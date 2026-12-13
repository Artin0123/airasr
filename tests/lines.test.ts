import assert from "node:assert/strict";
import test from "node:test";
import { formatSegmentsToLines, formatTimestamp, formatWordsToLines } from "../src/lines.ts";

test("formatTimestamp formats seconds as m:ss", () => {
  assert.equal(formatTimestamp(0), "0:00");
  assert.equal(formatTimestamp(5.9), "0:05");
  assert.equal(formatTimestamp(65), "1:05");
  assert.equal(formatTimestamp(600), "10:00");
});

test("formatWordsToLines breaks on sentence punctuation and joins CJK without spaces", () => {
  const result = formatWordsToLines([
    { word: "今", start: 0.0, end: 0.2 },
    { word: "天", start: 0.2, end: 0.4 },
    { word: "天氣", start: 0.4, end: 0.7 },
    { word: "不錯。", start: 0.7, end: 1.0 },
    { word: "我們", start: 1.2, end: 1.5 },
    { word: "出發！", start: 1.5, end: 1.9 },
  ]);

  assert.deepEqual(result.lines, ["[0:00] 今天天氣不錯。", "[0:01] 我們出發！"]);
});

test("formatWordsToLines ignores abbreviations and decimal numbers for sentence breaks", () => {
  const result = formatWordsToLines([
    { word: "Dr.", start: 0.0, end: 0.3 },
    { word: "Smith", start: 0.3, end: 0.6 },
    { word: "paid", start: 0.6, end: 0.8 },
    { word: "3.14", start: 0.8, end: 1.1 },
    { word: "dollars.", start: 1.1, end: 1.5 },
  ]);

  assert.deepEqual(result.lines, ["[0:00] Dr. Smith paid 3.14 dollars."]);
});

test("formatWordsToLines breaks on >= 1.0s gap unless line is too short", () => {
  const shortKept = formatWordsToLines([
    { word: "好", start: 0.0, end: 0.2 },
    { word: "的", start: 0.2, end: 0.4 },
    { word: "我", start: 1.6, end: 1.8 },
    { word: "知道了。", start: 1.8, end: 2.2 },
  ]);
  assert.deepEqual(shortKept.lines, ["[0:00] 好的我知道了。"]);

  const longEnoughBreak = formatWordsToLines([
    { word: "第一段", start: 0.0, end: 0.5 },
    { word: "測試", start: 0.5, end: 0.9 },
    { word: "內容", start: 0.9, end: 1.2 },
    { word: "第二段", start: 2.5, end: 3.0 },
  ]);
  assert.deepEqual(longEnoughBreak.lines, ["[0:00] 第一段測試內容", "[0:02] 第二段"]);
});

test("formatWordsToLines splits lines exceeding 12 seconds at clause punctuation or max gap", () => {
  const result = formatWordsToLines([
    { word: "前半段", start: 0.0, end: 2.0 },
    { word: "內容，", start: 2.0, end: 5.0 },
    { word: "後半段", start: 5.1, end: 10.0 },
    { word: "結束", start: 10.0, end: 14.0 },
  ]);
  assert.deepEqual(result.lines, ["[0:00] 前半段內容，", "[0:05] 後半段結束"]);
});

test("formatSegmentsToLines formats mistral segments", () => {
  const result = formatSegmentsToLines([
    { text: " Hello world ", start: 0, end: 2 },
    { text: "Next line", start: 65, end: 68 },
  ]);
  assert.deepEqual(result.lines, ["[0:00] Hello world", "[1:05] Next line"]);
});
