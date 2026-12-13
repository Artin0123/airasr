import { z } from "zod";

export const loginSchema = z.object({
  token: z.string().min(1, "請輸入連線密碼"),
});

const singleSourceBaseSchema = z.object({
  endpoint: z.string(),
  key: z.string(),
  model: z.string(),
  lang: z.string(),
});

const googleSingleSourceSchema = singleSourceBaseSchema.extend({
  variant: z.enum(["verbatim", "smart"]),
});

const realtimeSourceSchema = z.object({
  endpoint: z.string(),
  key: z.string(),
  model: z.string(),
  lang: z.string(),
});

export const settingsSchema = z.object({
  updatedAt: z.number().nonnegative(),
  activeSingle: z.enum(["", "groq", "google", "mistral"]),
  sources: z.object({
    single: z.object({
      groq: singleSourceBaseSchema,
      google: googleSingleSourceSchema,
      mistral: singleSourceBaseSchema,
    }),
    realtime: z.object({
      google: realtimeSourceSchema,
    }),
  }),
  polish: z.object({
    enabled: z.boolean(),
    endpoint: z.string(),
    key: z.string(),
    model: z.string(),
    prompt: z.string(),
  }),
  vocab: z.object({
    enabled: z.boolean(),
    text: z.string(),
  }),
});

export const putSettingsSchema = z.object({
  settings: settingsSchema,
});

export const polishSchema = z.object({
  text: z.string(),
});

export const transcribeFieldsSchema = z.object({
  provider: z.enum(["groq", "google", "mistral"]),
  timestamps: z.enum(["0", "1"]).default("0"),
  useVocab: z.enum(["0", "1"]).default("0"),
});
