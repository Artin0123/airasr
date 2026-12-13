export interface WordTimestamp {
  word: string;
  start: number;
  end: number;
}

export interface SegmentTimestamp {
  text: string;
  start: number;
  end: number;
}

const CJK_CHAR_RE = /[\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff\u3040-\u30ff\uac00-\ud7af]/;
const LATIN_OR_DIGIT_RE = /[A-Za-z0-9]/;
const SENTENCE_END_RE = /[。！？；.!?;][”’"'」』）)]*$/;
const CLAUSE_PUNCT_RE = /[，、：,:—–]$/;
const ABBREVIATIONS = new Set([
  "mr.",
  "mrs.",
  "ms.",
  "dr.",
  "prof.",
  "sr.",
  "jr.",
  "vs.",
  "etc.",
  "e.g.",
  "i.e.",
  "u.s.",
  "u.k.",
  "a.m.",
  "p.m.",
  "no.",
  "st.",
  "ave.",
  "inc.",
  "ltd.",
  "co.",
]);

export function formatTimestamp(seconds: number): string {
  const safe = Number.isFinite(seconds) ? Math.max(0, Math.floor(seconds)) : 0;
  const mins = Math.floor(safe / 60);
  const secs = safe % 60;
  return `${mins}:${String(secs).padStart(2, "0")}`;
}

export function joinWords(words: WordTimestamp[]): string {
  let result = "";

  for (const item of words) {
    const token = item.word;
    if (!token) continue;

    if (!result) {
      result = token.trimStart();
      continue;
    }

    const trimmedToken = token.trimStart();
    if (!trimmedToken) continue;

    const hasLeadingSpace = token.length !== trimmedToken.length;
    const prevLast = result[result.length - 1];
    const nextFirst = trimmedToken[0];

    const prevIsCjk = CJK_CHAR_RE.test(prevLast);
    const nextIsCjk = CJK_CHAR_RE.test(nextFirst);

    if (prevIsCjk && nextIsCjk) {
      result += trimmedToken;
    } else if (LATIN_OR_DIGIT_RE.test(prevLast) && LATIN_OR_DIGIT_RE.test(nextFirst)) {
      result += ` ${trimmedToken}`;
    } else if (
      /[.,!?;:]/.test(prevLast) &&
      LATIN_OR_DIGIT_RE.test(nextFirst) &&
      !(prevLast === "." && /\d\.$/.test(result) && /^\d/.test(trimmedToken))
    ) {
      result += ` ${trimmedToken}`;
    } else if (hasLeadingSpace && !prevIsCjk && !nextIsCjk) {
      result += ` ${trimmedToken}`;
    } else {
      result += trimmedToken;
    }
  }

  return result.trim();
}

function isSentenceBoundary(current: WordTimestamp, next: WordTimestamp | undefined): boolean {
  const trimmed = current.word.trim();
  if (!trimmed || !SENTENCE_END_RE.test(trimmed)) {
    return false;
  }

  const lower = trimmed.toLowerCase();
  if (ABBREVIATIONS.has(lower)) {
    return false;
  }

  if (/^\d+\.$/.test(trimmed) && next && /^\d/.test(next.word.trim())) {
    return false;
  }

  return true;
}

function getCharLimit(text: string): number {
  return CJK_CHAR_RE.test(text) ? 36 : 80;
}

function nonSpaceLength(words: WordTimestamp[]): number {
  let len = 0;
  for (const w of words) {
    len += w.word.replace(/\s+/g, "").length;
  }
  return len;
}

function splitLongLine(words: WordTimestamp[]): WordTimestamp[][] {
  if (words.length <= 1) {
    return [words];
  }

  const joined = joinWords(words);
  const duration = words[words.length - 1].end - words[0].start;
  const charLimit = getCharLimit(joined);

  if (duration <= 12 && joined.length <= charLimit) {
    return [words];
  }

  const mid = Math.floor(words.length / 2);
  let bestClauseIdx = -1;
  let bestClauseDist = Number.POSITIVE_INFINITY;

  for (let i = 0; i < words.length - 1; i++) {
    const trimmed = words[i].word.trim();
    if (CLAUSE_PUNCT_RE.test(trimmed)) {
      const dist = Math.abs(i + 1 - mid);
      if (dist < bestClauseDist) {
        bestClauseDist = dist;
        bestClauseIdx = i + 1;
      }
    }
  }

  let splitIdx = bestClauseIdx;
  if (splitIdx === -1) {
    let maxGap = -1;
    let maxGapIdx = mid;
    for (let i = 0; i < words.length - 1; i++) {
      const gap = words[i + 1].start - words[i].end;
      if (gap > maxGap) {
        maxGap = gap;
        maxGapIdx = i + 1;
      }
    }
    splitIdx = maxGapIdx;
  }

  if (splitIdx <= 0 || splitIdx >= words.length) {
    splitIdx = mid;
  }

  const left = words.slice(0, splitIdx);
  const right = words.slice(splitIdx);
  return [...splitLongLine(left), ...splitLongLine(right)];
}

export function formatWordsToLines(words: WordTimestamp[]): { text: string; lines: string[] } {
  const cleaned = words.filter((w) => w.word.trim().length > 0);
  if (cleaned.length === 0) {
    return { text: "", lines: [] };
  }

  const groups: WordTimestamp[][] = [];
  let current: WordTimestamp[] = [];

  for (let i = 0; i < cleaned.length; i++) {
    const word = cleaned[i];
    const next = cleaned[i + 1];
    current.push(word);

    if (!next) {
      break;
    }

    if (isSentenceBoundary(word, next)) {
      groups.push(current);
      current = [];
      continue;
    }

    const gap = next.start - word.end;
    if (gap >= 1.0) {
      const tooShort = current.length < 3 && nonSpaceLength(current) < 8;
      if (!tooShort) {
        groups.push(current);
        current = [];
      }
    }
  }

  if (current.length > 0) {
    groups.push(current);
  }

  const finalGroups: WordTimestamp[][] = [];
  for (const group of groups) {
    finalGroups.push(...splitLongLine(group));
  }

  const lines = finalGroups
    .map((group) => {
      const text = joinWords(group);
      if (!text) return "";
      return `[${formatTimestamp(group[0].start)}] ${text}`;
    })
    .filter((line) => line.length > 0);

  return {
    text: lines.join("\n"),
    lines,
  };
}

export function formatSegmentsToLines(segments: SegmentTimestamp[]): {
  text: string;
  lines: string[];
} {
  const lines = segments
    .map((seg) => {
      const text = seg.text.trim();
      if (!text) return "";
      return `[${formatTimestamp(seg.start)}] ${text}`;
    })
    .filter((line) => line.length > 0);

  return {
    text: lines.join("\n"),
    lines,
  };
}
