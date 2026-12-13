/**
 * 解析詞彙表文字（一行一詞、去除前後空白、移除空行並保留順序去重）
 */
export function parseVocab(text: string): string[] {
  const seen = new Set<string>();
  const result: string[] = [];

  for (const rawLine of text.split(/\r?\n/)) {
    const term = rawLine.trim();
    if (!term || seen.has(term)) {
      continue;
    }
    seen.add(term);
    result.push(term);
  }

  return result;
}

/**
 * 解析單行詞彙輸入（支援英文逗號、中文逗號與換行分隔、去空白並保留順序去重）
 */
export function parseVocabInput(raw: string): string[] {
  const seen = new Set<string>();
  const result: string[] = [];

  for (const part of raw.split(/[,，\r\n]+/)) {
    const term = part.trim();
    if (!term || seen.has(term)) {
      continue;
    }
    seen.add(term);
    result.push(term);
  }

  return result;
}
