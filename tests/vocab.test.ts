import assert from "node:assert/strict";
import test from "node:test";
import { parseVocab, parseVocabInput } from "../shared/vocab.ts";

test("parseVocab strips whitespace, ignores blank lines, and deduplicates in order", () => {
  const input = "\n  Gemini  \r\nKubernetes\n\n  Gemini \nBigQuery\n  \nKubernetes\n";
  assert.deepEqual(parseVocab(input), ["Gemini", "Kubernetes", "BigQuery"]);
});

test("parseVocab returns empty array for blank input", () => {
  assert.deepEqual(parseVocab("  \n \r\n "), []);
});

test("parseVocabInput splits by English/Chinese commas and newlines, deduplicating in order", () => {
  const input = " Gemini, Kubernetes，BigQuery ,  Gemini,\nCloudflare , ";
  assert.deepEqual(parseVocabInput(input), ["Gemini", "Kubernetes", "BigQuery", "Cloudflare"]);
});

test("parseVocabInput returns empty array for empty or separator-only input", () => {
  assert.deepEqual(parseVocabInput(" , ， \n "), []);
});
