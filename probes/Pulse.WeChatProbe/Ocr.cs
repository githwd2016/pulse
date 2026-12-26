using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace Pulse.WeChatProbe;

internal sealed class OcrWordRecord
{
    public string Text { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
}

internal sealed class OcrOutcome
{
    public bool Success { get; set; }
    public string EngineLanguage { get; set; } = "";
    public int Scale { get; set; } = 1;
    public double DurationMs { get; set; }
    public List<string> RawLines { get; set; } = new();
    public List<string> Lines { get; set; } = new();
    public List<List<OcrWordRecord>> LineWords { get; set; } = new();
    public string Sender { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? Error { get; set; }
}

/// <summary>用 Windows 自带的文字识别（Windows.Media.Ocr）识别中文和英文。</summary>
internal static class OcrService
{
    public static string DescribeAvailableLanguages()
    {
        try
        {
            var tags = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
            return tags.Length == 0 ? "(none)" : string.Join(", ", tags);
        }
        catch (Exception ex)
        {
            return "(unavailable: " + ex.Message + ")";
        }
    }

    public static OcrEngine? CreateEngine(string? preferredTag)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(preferredTag)) candidates.Add(preferredTag!);
        candidates.AddRange(new[] { "zh-Hans-CN", "zh-Hans", "zh-CN" });

        foreach (var tag in candidates)
        {
            try
            {
                var language = new Language(tag);
                var engine = OcrEngine.TryCreateFromLanguage(language);
                if (engine != null) return engine;
            }
            catch
            {
                // 该语言标识不可用，试下一个。
            }
        }
        try
        {
            return OcrEngine.TryCreateFromUserProfileLanguages();
        }
        catch
        {
            return null;
        }
    }

    public static async Task<OcrOutcome> RecognizeAsync(OcrEngine engine, byte[] bgra, int width, int height, int scale = 2)
    {
        var sw = Stopwatch.StartNew();
        var outcome = new OcrOutcome();
        try
        {
            outcome.EngineLanguage = engine.RecognizerLanguage.LanguageTag;
            // DIB 的 alpha 字节未使用（为 0），改成不透明，避免被当作全透明图像。
            var pixels = new byte[bgra.Length];
            Buffer.BlockCopy(bgra, 0, pixels, 0, bgra.Length);
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

            // 实测 290×152 的原始截图里，Windows OCR 会漏掉较大的第一行文字；
            // 放大 2 倍后再识别能同时读出第一行和第二行。
            int ocrWidth = width;
            int ocrHeight = height;
            if (scale > 1)
            {
                pixels = Upscale(pixels, width, height, scale, out ocrWidth, out ocrHeight);
                outcome.Scale = scale;
            }

            using var softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                pixels.AsBuffer(),
                BitmapPixelFormat.Bgra8,
                ocrWidth,
                ocrHeight,
                BitmapAlphaMode.Premultiplied);

            OcrResult result = await engine.RecognizeAsync(softwareBitmap);
            foreach (OcrLine line in result.Lines)
            {
                outcome.RawLines.Add(line.Text);
                var words = new List<OcrWordRecord>();
                foreach (OcrWord word in line.Words)
                {
                    words.Add(new OcrWordRecord
                    {
                        Text = word.Text,
                        X = Math.Round(word.BoundingRect.X, 1),
                        Y = Math.Round(word.BoundingRect.Y, 1),
                        Width = Math.Round(word.BoundingRect.Width, 1),
                        Height = Math.Round(word.BoundingRect.Height, 1),
                    });
                }
                outcome.LineWords.Add(words);
                outcome.Lines.Add(JoinWords(words));
            }

            Split(outcome.Lines, out var sender, out var summary);
            outcome.Sender = sender;
            outcome.Summary = summary;
            outcome.Success = true;
        }
        catch (Exception ex)
        {
            outcome.Error = ex.GetType().Name + ": " + ex.Message;
        }
        outcome.DurationMs = sw.Elapsed.TotalMilliseconds;
        return outcome;
    }

    /// <summary>双线性放大 BGRA 图像（文字识别前使用）。</summary>
    private static byte[] Upscale(byte[] src, int width, int height, int scale, out int newWidth, out int newHeight)
    {
        newWidth = width * scale;
        newHeight = height * scale;
        var dst = new byte[newWidth * newHeight * 4];
        for (int y = 0; y < newHeight; y++)
        {
            double sy = (y + 0.5) / scale - 0.5;
            int y0 = (int)Math.Floor(sy);
            double fy = sy - y0;
            int y1 = Math.Clamp(y0 + 1, 0, height - 1);
            y0 = Math.Clamp(y0, 0, height - 1);
            for (int x = 0; x < newWidth; x++)
            {
                double sx = (x + 0.5) / scale - 0.5;
                int x0 = (int)Math.Floor(sx);
                double fx = sx - x0;
                int x1 = Math.Clamp(x0 + 1, 0, width - 1);
                x0 = Math.Clamp(x0, 0, width - 1);
                int o00 = (y0 * width + x0) * 4;
                int o10 = (y0 * width + x1) * 4;
                int o01 = (y1 * width + x0) * 4;
                int o11 = (y1 * width + x1) * 4;
                int d = (y * newWidth + x) * 4;
                double w00 = (1 - fx) * (1 - fy), w10 = fx * (1 - fy), w01 = (1 - fx) * fy, w11 = fx * fy;
                for (int c = 0; c < 3; c++)
                {
                    dst[d + c] = (byte)Math.Round(src[o00 + c] * w00 + src[o10 + c] * w10 + src[o01 + c] * w01 + src[o11 + c] * w11);
                }
                dst[d + 3] = 255;
            }
        }
        return dst;
    }

    /// <summary>按方案 4.4 节：第一行作为发信人，其余作为摘要。</summary>
    public static void Split(IReadOnlyList<string> lines, out string sender, out string summary)
    {
        var nonEmpty = lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (nonEmpty.Count == 0)
        {
            sender = "";
            summary = "";
            return;
        }
        sender = nonEmpty[0];
        summary = string.Join("\n", nonEmpty.Skip(1));
    }

    private static string JoinWords(IReadOnlyList<OcrWordRecord> words)
    {
        var sb = new StringBuilder();
        foreach (var word in words)
        {
            var text = word.Text;
            if (string.IsNullOrEmpty(text)) continue;
            if (sb.Length > 0 && NeedsSpace(sb[^1], text[0])) sb.Append(' ');
            sb.Append(text);
        }
        return sb.ToString().Trim();
    }

    private static bool NeedsSpace(char previous, char next)
    {
        // 中文（含中文标点、全角字符）之间不补空格；其余情况按英文单词用空格分开。
        if (IsCjk(previous) || IsCjk(next)) return false;
        return true;
    }

    private static bool IsCjk(char c)
    {
        return (c >= 0x4E00 && c <= 0x9FFF)   // CJK Unified Ideographs
            || (c >= 0x3400 && c <= 0x4DBF)   // Extension A
            || (c >= 0x3000 && c <= 0x303F)   // CJK punctuation
            || (c >= 0xFF00 && c <= 0xFFEF)   // Fullwidth forms
            || (c >= 0xF900 && c <= 0xFAFF);  // Compatibility ideographs
    }
}
