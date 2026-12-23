# 提示音試聽：換聲音前先在這裡試，選好後把參數搬進 client/src/SoundCue.cs。目前用的是第 6 組「氣泡滑音」。
#
#   .\client\sound-preview.ps1 -List              列出所有選項
#   .\client\sound-preview.ps1 3                  播第 3 組：開始音，停一下，結束音
#   .\client\sound-preview.ps1 3 -Which start     只播開始音（end 只播結束音）
#   .\client\sound-preview.ps1 3 -Volume 0.15     調音量（峰值 0～1，預設 0.25；目前用的是 0.22）
#   .\client\sound-preview.ps1 -All               全部依序播一輪
#
# 自訂（不用 preset 編號）：
#   .\client\sound-preview.ps1 -Start "784,1047" -End "1047,784" -Timbre marimba -NoteMs 300 -GapMs 90 -DecayMs 100
#     -Start/-End  逗號分隔的頻率（Hz），依序間隔 GapMs 響起
#     -Timbre      sine / soft / marimba / bell / wood
#     -DecayMs     音量衰減的快慢（越小越短促；0 表示不衰減，只有頭尾淡入淡出）

param(
  [Parameter(Position = 0)][int]$Preset = 0,
  [ValidateSet("both", "start", "end")][string]$Which = "both",
  [double]$Volume = 0.25,
  [switch]$List,
  [switch]$All,
  [string]$Start,
  [string]$End,
  [ValidateSet("sine", "soft", "marimba", "bell", "wood")][string]$Timbre = "soft",
  [int]$NoteMs = 250,
  [int]$GapMs = 80,
  [int]$DecayMs = 80
)

$ErrorActionPreference = "Stop"

if (-not ("SoundPreview" -as [type])) {
  Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

public static class SoundPreview
{
    const int Rate = 48000;

    // 一個音：at 起始時間、f0→f1 頻率（不同就是滑音）、dur 長度、tau 衰減時間常數（0 = 不衰減）
    public sealed class Note
    {
        public double At, F0, F1, Dur, Tau;
        public string Timbre;
        public Note(double at, double f0, double f1, double dur, double tau, string timbre)
        { At = at; F0 = f0; F1 = f1; Dur = dur; Tau = tau; Timbre = timbre; }
    }

    // 泛音：{ 頻率倍數, 音量, 衰減倍數（越大高頻消失越快）}
    static double[][] Partials(string timbre)
    {
        switch (timbre)
        {
            case "soft":    return new[] { new[] { 1.0, 1.0, 1.0 }, new[] { 2.0, 0.15, 1.6 }, new[] { 3.0, 0.05, 2.2 } };
            case "marimba": return new[] { new[] { 1.0, 1.0, 1.0 }, new[] { 3.93, 0.35, 3.0 }, new[] { 9.2, 0.1, 6.0 } };
            case "bell":    return new[] { new[] { 1.0, 1.0, 1.0 }, new[] { 2.0, 0.5, 1.4 }, new[] { 2.76, 0.35, 1.8 }, new[] { 5.4, 0.15, 2.6 }, new[] { 8.93, 0.06, 3.5 } };
            case "wood":    return new[] { new[] { 1.0, 1.0, 1.0 }, new[] { 2.7, 0.45, 1.8 }, new[] { 5.1, 0.2, 2.5 } };
            default:        return new[] { new[] { 1.0, 1.0, 1.0 } };
        }
    }

    public static byte[] Render(IList<Note> notes, double volume)
    {
        double total = 0;
        foreach (Note n in notes) total = Math.Max(total, n.At + n.Dur);
        float[] mix = new float[(int)(total * Rate / 1000) + Rate / 100];
        foreach (Note n in notes)
        {
            int start = (int)(n.At * Rate / 1000);
            int len = (int)(n.Dur * Rate / 1000);
            int attack = Rate * 4 / 1000, release = Rate * 8 / 1000;
            foreach (double[] p in Partials(n.Timbre))
            {
                double phase = 0;
                for (int i = 0; i < len && start + i < mix.Length; i++)
                {
                    double t = i / (double)len;
                    double f = (n.F0 + (n.F1 - n.F0) * t) * p[0];
                    if (f >= Rate / 2) break;
                    phase += 2 * Math.PI * f / Rate;
                    double env = n.Tau > 0 ? Math.Exp(-(i * 1000.0 / Rate) * p[2] / n.Tau) : 1.0;
                    if (i < attack) env *= i / (double)attack;                  // 淡入，避免爆音
                    if (len - i < release) env *= (len - i) / (double)release;  // 結尾淡出到 0
                    mix[start + i] += (float)(Math.Sin(phase) * p[1] * env);
                }
            }
        }
        float peak = 0;
        foreach (float v in mix) peak = Math.Max(peak, Math.Abs(v));
        double k = peak > 0 ? volume / peak : 0;
        byte[] pcm = new byte[mix.Length * 2];
        for (int i = 0; i < mix.Length; i++)
        {
            short s = (short)Math.Round(Math.Max(-1, Math.Min(1, mix[i] * k)) * 32767);
            pcm[2 * i] = (byte)(s & 0xFF);
            pcm[2 * i + 1] = (byte)((s >> 8) & 0xFF);
        }
        return Wav(pcm);
    }

    static byte[] Wav(byte[] pcm)
    {
        MemoryStream ms = new MemoryStream();
        BinaryWriter w = new BinaryWriter(ms);
        w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + pcm.Length);
        w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' }); w.Write(16);
        w.Write((short)1); w.Write((short)1); w.Write(Rate); w.Write(Rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(pcm.Length); w.Write(pcm);
        return ms.ToArray();
    }

    // 直接用系統的 PlaySound：SoundPlayer 在 PowerShell 7 要另外引用組件，這個兩個版本都能用
    [DllImport("winmm.dll")]
    static extern bool PlaySound(byte[] sound, IntPtr hmod, uint flags);
    const uint SND_SYNC = 0x0000, SND_MEMORY = 0x0004, SND_NODEFAULT = 0x0002;

    public static void Play(IList<Note> notes, double volume)
    {
        PlaySound(Render(notes, volume), IntPtr.Zero, SND_SYNC | SND_MEMORY | SND_NODEFAULT);
    }

    // 依序響起的幾個音
    public static List<Note> Seq(double[] freqs, double gap, double dur, double tau, string timbre)
    {
        List<Note> list = new List<Note>();
        for (int i = 0; i < freqs.Length; i++) list.Add(new Note(i * gap, freqs[i], freqs[i], dur, tau, timbre));
        return list;
    }

    public static List<Note> Sweep(double f0, double f1, double dur, double tau)
    {
        return new List<Note> { new Note(0, f0, f1, dur, tau, "sine") };
    }
}
'@
}

# 前面的逗號讓 PowerShell 不要把清單拆開
function Seq($freqs, $gap, $dur, $tau, $timbre) { return , [SoundPreview]::Seq([double[]]$freqs, $gap, $dur, $tau, $timbre) }

# 每組：名稱、說明、開始音、結束音
$presets = @(
  @{ Name = "目前";        Desc = "單一純正弦 1046 / 784 Hz，90 ms，無衰減（比較用）";            S = (Seq @(1046) 0 90 0 "sine");                    E = (Seq @(784) 0 90 0 "sine") },
  @{ Name = "柔和單音";    Desc = "加一點泛音、自然衰減的單音，880 / 660 Hz";                      S = (Seq @(880) 0 250 70 "soft");                   E = (Seq @(660) 0 250 70 "soft") },
  @{ Name = "雙音上下行";  Desc = "開始 C6→E6 往上，結束 E6→C6 往下";                            S = (Seq @(1047, 1319) 80 220 65 "soft");           E = (Seq @(1319, 1047) 80 220 65 "soft") },
  @{ Name = "木琴";        Desc = "馬林巴音色雙音，開始 G5→C6，結束 C6→G5";                       S = (Seq @(784, 1047) 90 350 100 "marimba");        E = (Seq @(1047, 784) 90 350 100 "marimba") },
  @{ Name = "鈴聲";        Desc = "清脆的鐘鈴單音、尾音較長，開始 E6，結束 B5";                     S = (Seq @(1319) 0 700 250 "bell");                 E = (Seq @(988) 0 700 250 "bell") },
  @{ Name = "氣泡滑音";    Desc = "很短的滑音：開始往上滑，結束往下滑（類似視訊會議開關麥克風）"; S = [SoundPreview]::Sweep(420, 950, 75, 45);        E = [SoundPreview]::Sweep(950, 420, 75, 45) },
  @{ Name = "木魚輕敲";    Desc = "短促的木頭敲擊，開始高、結束低";                                 S = (Seq @(1400) 0 90 18 "wood");                   E = (Seq @(1000) 0 90 18 "wood") },
  @{ Name = "三音琶音";    Desc = "C 大三和弦快速琶音，開始往上，結束往下";                         S = (Seq @(523, 659, 784) 55 260 80 "soft");        E = (Seq @(784, 659, 523) 55 260 80 "soft") },
  @{ Name = "低音柔和";    Desc = "較低沉的柔和單音，523 / 392 Hz，比較不刺耳";                    S = (Seq @(523) 0 220 60 "soft");                   E = (Seq @(392) 0 220 60 "soft") }
)

function Show-List {
  for ($i = 0; $i -lt $presets.Count; $i++) { "{0}. {1}：{2}" -f ($i + 1), $presets[$i].Name, $presets[$i].Desc }
}

function Play-Pair($s, $e, $label) {
  if ($label) { Write-Host $label }
  if ($Which -ne "end") { Write-Host "  開始音"; [SoundPreview]::Play($s, $Volume) }
  if ($Which -eq "both") { Start-Sleep -Milliseconds 600 }
  if ($Which -ne "start") { Write-Host "  結束音"; [SoundPreview]::Play($e, $Volume) }
}

if ($List) { Show-List; return }

if ($Start -or $End) {
  $s = if ($Start) { Seq ([double[]]($Start -split ",")) $GapMs $NoteMs $DecayMs $Timbre } else { $null }
  $e = if ($End) { Seq ([double[]]($End -split ",")) $GapMs $NoteMs $DecayMs $Timbre } else { $null }
  if (-not $s) { $Which = "end" } elseif (-not $e) { $Which = "start" }
  Play-Pair $s $e ("自訂：{0} 音色，每音 {1} ms，間隔 {2} ms，衰減 {3} ms" -f $Timbre, $NoteMs, $GapMs, $DecayMs)
  return
}

if ($All) {
  for ($i = 0; $i -lt $presets.Count; $i++) {
    Play-Pair $presets[$i].S $presets[$i].E ("{0}. {1}" -f ($i + 1), $presets[$i].Name)
    Start-Sleep -Milliseconds 1200
  }
  return
}

if ($Preset -lt 1 -or $Preset -gt $presets.Count) { Show-List; Write-Host "`n請給一個編號，例如：.\client\sound-preview.ps1 3"; return }
$p = $presets[$Preset - 1]
Play-Pair $p.S $p.E ("{0}. {1}：{2}" -f $Preset, $p.Name, $p.Desc)
