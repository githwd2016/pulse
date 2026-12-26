using System.Runtime.InteropServices;

namespace Pulse.WeChatProbe;

/// <summary>一次截图尝试的结果。</summary>
internal sealed class CaptureAttempt
{
    public string Method { get; set; } = "";
    public bool ApiOk { get; set; }
    public bool Blank { get; set; }
    public double DurationMs { get; set; }
    public double MeanLuma { get; set; }
    public double StdLuma { get; set; }
    public int UniqueColors { get; set; }
    public string? Error { get; set; }
}

internal sealed class CaptureResult
{
    public byte[] Pixels { get; set; } = Array.Empty<byte>();
    public int Width { get; set; }
    public int Height { get; set; }
    public bool Success { get; set; }
    public string Method { get; set; } = "";
    public double TotalMs { get; set; }
    public List<CaptureAttempt> Attempts { get; set; } = new();
}

/// <summary>截取窗口图像：先让窗口自己绘制（PrintWindow），不成功再复制屏幕上窗口所在的区域（BitBlt）。</summary>
internal static class Capture
{
    public static unsafe CaptureResult CaptureWindow(IntPtr hwnd, Native.RECT rect, int maxRetries = 1)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int width = rect.Width;
        int height = rect.Height;
        var result = new CaptureResult { Width = width, Height = height };
        if (width <= 0 || height <= 0)
        {
            result.Attempts.Add(new CaptureAttempt { Method = "none", Error = "窗口大小无效" });
            result.TotalMs = sw.Elapsed.TotalMilliseconds;
            return result;
        }

        int bytes = width * height * 4;
        var buffer = new byte[bytes];
        var best = new byte[bytes];
        bool haveBest = false;

        for (int round = 0; round <= maxRetries; round++)
        {
            if (round > 0)
            {
                // 窗口刚出现时可能还没有画出内容，等一小会儿再试一次。
                Thread.Sleep(15);
            }

            // 第一步：请窗口自己把内容画到图像上。
            foreach (uint flag in new[] { Native.PW_RENDERFULLCONTENT, 0u })
            {
                var attempt = new CaptureAttempt { Method = flag == Native.PW_RENDERFULLCONTENT ? "PrintWindow(2)" : "PrintWindow(0)" };
                var t = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    bool ok = PrintWindowToBuffer(hwnd, width, height, flag, buffer);
                    attempt.ApiOk = ok;
                    if (ok)
                    {
                        Analyze(buffer, width, height, attempt);
                        attempt.Blank = IsBlank(attempt);
                    }
                }
                catch (Exception ex)
                {
                    attempt.Error = ex.Message;
                }
                attempt.DurationMs = t.Elapsed.TotalMilliseconds;
                result.Attempts.Add(attempt);
                if (attempt.ApiOk && !attempt.Blank)
                {
                    Buffer.BlockCopy(buffer, 0, best, 0, bytes);
                    haveBest = true;
                    result.Method = attempt.Method;
                    break;
                }
            }
            if (haveBest) break;

            // 第二步：复制屏幕上这个窗口所在的区域。
            {
                var attempt = new CaptureAttempt { Method = "Screen(BitBlt)" };
                var t = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    bool ok = CopyScreenToBuffer(rect, width, height, buffer);
                    attempt.ApiOk = ok;
                    if (ok)
                    {
                        Analyze(buffer, width, height, attempt);
                        attempt.Blank = IsBlank(attempt);
                    }
                }
                catch (Exception ex)
                {
                    attempt.Error = ex.Message;
                }
                attempt.DurationMs = t.Elapsed.TotalMilliseconds;
                result.Attempts.Add(attempt);
                if (attempt.ApiOk && !attempt.Blank)
                {
                    Buffer.BlockCopy(buffer, 0, best, 0, bytes);
                    haveBest = true;
                    result.Method = attempt.Method;
                    break;
                }
            }
        }

        result.Success = haveBest;
        if (haveBest)
        {
            result.Pixels = best;
        }
        result.TotalMs = sw.Elapsed.TotalMilliseconds;
        return result;
    }

    private static unsafe bool PrintWindowToBuffer(IntPtr hwnd, int width, int height, uint flags, byte[] buffer)
    {
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        IntPtr bits = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr old = IntPtr.Zero;
        try
        {
            var bmi = new Native.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = width;
            bmi.bmiHeader.biHeight = -height; // top-down
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = Native.BI_RGB;

            bitmap = Native.CreateDIBSection(memDc, ref bmi, Native.DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;

            old = Native.SelectObject(memDc, bitmap);
            bool ok = Native.PrintWindow(hwnd, memDc, flags);
            if (ok)
            {
                Marshal.Copy(bits, buffer, 0, buffer.Length);
            }
            return ok;
        }
        finally
        {
            if (old != IntPtr.Zero) Native.SelectObject(memDc, old);
            if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) Native.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static unsafe bool CopyScreenToBuffer(Native.RECT rect, int width, int height, byte[] buffer)
    {
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        IntPtr memDc = Native.CreateCompatibleDC(screenDc);
        IntPtr bits = IntPtr.Zero;
        IntPtr bitmap = IntPtr.Zero;
        IntPtr old = IntPtr.Zero;
        try
        {
            var bmi = new Native.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<Native.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = width;
            bmi.bmiHeader.biHeight = -height;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = Native.BI_RGB;

            bitmap = Native.CreateDIBSection(memDc, ref bmi, Native.DIB_RGB_COLORS, out bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) return false;

            old = Native.SelectObject(memDc, bitmap);
            bool ok = Native.BitBlt(memDc, 0, 0, width, height, screenDc, rect.Left, rect.Top, Native.SRCCOPY);
            if (ok)
            {
                Marshal.Copy(bits, buffer, 0, buffer.Length);
            }
            return ok;
        }
        finally
        {
            if (old != IntPtr.Zero) Native.SelectObject(memDc, old);
            if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
            if (memDc != IntPtr.Zero) Native.DeleteDC(memDc);
            if (screenDc != IntPtr.Zero) Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private static void Analyze(byte[] bgra, int width, int height, CaptureAttempt attempt)
    {
        int count = width * height;
        if (count <= 0) return;
        double sum = 0;
        double sumSq = 0;
        var colors = new HashSet<int>(Math.Min(count, 4096));
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            int b = bgra[o];
            int g = bgra[o + 1];
            int r = bgra[o + 2];
            int lum = (r * 299 + g * 587 + b * 114) / 1000;
            sum += lum;
            sumSq += (double)lum * lum;
            if (colors.Count < 4096) colors.Add((r << 16) | (g << 8) | b);
        }
        double mean = sum / count;
        double variance = Math.Max(0, sumSq / count - mean * mean);
        attempt.MeanLuma = Math.Round(mean, 2);
        attempt.StdLuma = Math.Round(Math.Sqrt(variance), 2);
        attempt.UniqueColors = colors.Count;
    }

    private static bool IsBlank(CaptureAttempt attempt)
    {
        // 几乎纯色的图像视为没有截到内容（空白或全黑）。
        return attempt.StdLuma < 2.0 || attempt.UniqueColors < 8;
    }

    /// <summary>保存为 32 位 BMP（仅用于人工核对截图质量，默认不保存）。</summary>
    public static void SaveBmp(string path, byte[] bgra, int width, int height)
    {
        int rowBytes = width * 4;
        int imageSize = rowBytes * height;
        int fileSize = 54 + imageSize;
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var bw = new BinaryWriter(fs);
        bw.Write((byte)'B');
        bw.Write((byte)'M');
        bw.Write(fileSize);
        bw.Write(0);
        bw.Write(54);
        bw.Write(40);
        bw.Write(width);
        bw.Write(height);
        bw.Write((short)1);
        bw.Write((short)32);
        bw.Write(0);
        bw.Write(imageSize);
        bw.Write(2835);
        bw.Write(2835);
        bw.Write(0);
        bw.Write(0);
        // BMP 行从下到上保存；BGRA 与 BMP 的 32 位 BI_RGB 排列一致。
        for (int y = height - 1; y >= 0; y--)
        {
            bw.Write(bgra, y * rowBytes, rowBytes);
        }
    }
}
