using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pulse.WeChatProbe;

internal sealed class ProbeOptions
{
    public string OutDir { get; set; } = "";
    public int DurationSeconds { get; set; } = 3600;
    public int PollIntervalMs { get; set; } = 100;
    public int TickMs { get; set; } = 10;
    public string ProcessName { get; set; } = "Weixin";
    public string ClassPrefix { get; set; } = "Qt";
    public string ClassContains { get; set; } = "QWindowToolSaveBits";
    public bool RequireTopmost { get; set; } = true;
    public bool ExcludeAppWindow { get; set; } = true;
    public int MinWidth { get; set; } = 40;
    public int MinHeight { get; set; } = 30;
    public int MaxWidth { get; set; } = 760;
    public int MaxHeight { get; set; } = 460;
    public string? SaveImagesDir { get; set; }
    public string? OcrLanguage { get; set; }
    public int OcrScale { get; set; } = 2;
    public int ExitAfter { get; set; } = 0;
    public string Label { get; set; } = "";

    public static ProbeOptions Parse(string[] args)
    {
        var o = new ProbeOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i];
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (a)
            {
                case "--out": o.OutDir = Next() ?? o.OutDir; break;
                case "--seconds": o.DurationSeconds = int.Parse(Next() ?? "3600"); break;
                case "--poll-ms": o.PollIntervalMs = int.Parse(Next() ?? "100"); break;
                case "--tick-ms": o.TickMs = int.Parse(Next() ?? "10"); break;
                case "--process": o.ProcessName = Next() ?? o.ProcessName; break;
                case "--class-prefix": o.ClassPrefix = Next() ?? o.ClassPrefix; break;
                case "--class-contains": o.ClassContains = Next() ?? o.ClassContains; break;
                case "--no-topmost": o.RequireTopmost = false; break;
                case "--allow-appwindow": o.ExcludeAppWindow = false; break;
                case "--min-width": o.MinWidth = int.Parse(Next() ?? "40"); break;
                case "--min-height": o.MinHeight = int.Parse(Next() ?? "30"); break;
                case "--max-width": o.MaxWidth = int.Parse(Next() ?? "760"); break;
                case "--max-height": o.MaxHeight = int.Parse(Next() ?? "460"); break;
                case "--save-images": o.SaveImagesDir = Next(); break;
                case "--ocr-lang": o.OcrLanguage = Next(); break;
                case "--ocr-scale": o.OcrScale = int.Parse(Next() ?? "2"); break;
                case "--exit-after": o.ExitAfter = int.Parse(Next() ?? "0"); break;
                case "--label": o.Label = Next() ?? ""; break;
                case "--help":
                case "-h":
                    PrintHelp();
                    Environment.Exit(0);
                    break;
                default:
                    Console.Error.WriteLine("未知参数: " + a + "（用 --help 查看用法）");
                    Environment.Exit(2);
                    break;
            }
        }
        if (string.IsNullOrWhiteSpace(o.OutDir))
        {
            o.OutDir = Path.Combine(Environment.CurrentDirectory, "probe-output");
        }
        return o;
    }

    private static void PrintHelp()
    {
        Console.WriteLine(
            "Pulse.WeChatProbe — T0.1 微信提醒窗口截图与文字识别试验程序\n" +
            "\n" +
            "用法: Pulse.WeChatProbe.exe [选项]\n" +
            "  --out <目录>             记录输出目录（默认 ./probe-output）\n" +
            "  --seconds <秒>           运行时长（默认 3600）\n" +
            "  --exit-after <次数>      记录到指定数量的提醒后自动退出（0 = 不限制）\n" +
            "  --label <文字>           给这次测试的标记（写进记录）\n" +
            "  --process <名称>         目标进程名，不含 .exe（默认 Weixin）\n" +
            "  --class-prefix <前缀>    窗口类别名前缀（默认 Qt）\n" +
            "  --class-contains <文字>  窗口类别名包含的文字（默认 QWindowToolSaveBits）\n" +
            "  --no-topmost             不要求窗口置顶\n" +
            "  --allow-appwindow        不排除任务栏窗口（WS_EX_APPWINDOW）\n" +
            "  --min-width/--min-height/--max-width/--max-height <像素>  窗口大小范围（默认 40×30 到 760×460）\n" +
            "  --save-images <目录>     保存每次成功截取的图像（BMP），默认不保存\n" +
            "  --ocr-lang <语言标识>    文字识别语言（默认优先 zh-Hans-CN）\n" +
            "  --ocr-scale <倍数>       识别前放大图像的倍数（默认 2）\n" +
            "  --poll-ms <毫秒>         完整扫描间隔（默认 100）\n" +
            "  --tick-ms <毫秒>         鼠标点击检查间隔（默认 10）\n");
    }
}

internal sealed class ReminderRecord
{
    public int Index { get; set; }
    public string Id { get; set; } = "";
    public long Hwnd { get; set; }
    public string ProcessName { get; set; } = "";
    public string ClassName { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    public string ExStyleFlags { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }

    public string DetectedAtLocal { get; set; } = "";
    public string DetectedBy { get; set; } = "";
    public string DetectedAtUtc { get; set; } = "";

    public double CaptureStartAfterDetectMs { get; set; }
    public double CaptureDurationMs { get; set; }
    public bool CaptureSuccess { get; set; }
    public string CaptureMethod { get; set; } = "";
    public List<CaptureAttempt> CaptureAttempts { get; set; } = new();
    public string? ImagePath { get; set; }

    public string? OcrStartedAtLocal { get; set; }
    public double OcrDurationMs { get; set; }
    public double OcrDoneAfterDetectMs { get; set; }
    public bool OcrSuccess { get; set; }
    public string OcrEngineLanguage { get; set; } = "";
    public int OcrScale { get; set; } = 1;
    public List<string> RawLines { get; set; } = new();
    public List<string> Lines { get; set; } = new();
    public List<List<OcrWordRecord>> LineWords { get; set; } = new();
    public string Sender { get; set; } = "";
    public string Summary { get; set; } = "";
    public string? OcrError { get; set; }

    public bool Clicked { get; set; }
    public double? ClickAfterDetectMs { get; set; }
    public string? ClickPoint { get; set; }
    public string? DisappearedAtLocal { get; set; }
    public string DisappearReason { get; set; } = "still_visible";
    public string DisappearDetectedBy { get; set; } = "";
    public double? VisibleDurationMs { get; set; }

    [JsonIgnore]
    public long DetectedTs { get; set; }
}

internal sealed class ProbeRecord
{
    public string Tool { get; set; } = "Pulse.WeChatProbe (T0.1)";
    public string Label { get; set; } = "";
    public string StartedAtLocal { get; set; } = "";
    public string StartedAtUtc { get; set; } = "";
    public string? EndedAtLocal { get; set; }
    public string MachineName { get; set; } = "";
    public string UserName { get; set; } = "";
    public string OsVersion { get; set; } = "";
    public string OcrAvailableLanguages { get; set; } = "";
    public ProbeOptions Config { get; set; } = new();
    public List<ReminderRecord> Reminders { get; set; } = new();
}

/// <summary>把记录写入 record.json 和 record.md。</summary>
internal sealed class RecordWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly ProbeRecord _record;
    private readonly string _jsonPath;
    private readonly string _markdownPath;
    private readonly object _gate = new();

    public RecordWriter(ProbeRecord record, string outDir)
    {
        _record = record;
        _jsonPath = Path.Combine(outDir, "record.json");
        _markdownPath = Path.Combine(outDir, "record.md");
    }

    public string JsonPath => _jsonPath;
    public string MarkdownPath => _markdownPath;

    public void Save()
    {
        lock (_gate)
        {
            string json = JsonSerializer.Serialize(_record, JsonOptions);
            WriteAtomic(_jsonPath, json);
            WriteAtomic(_markdownPath, BuildMarkdown(_record));
        }
    }

    private static void WriteAtomic(string path, string content)
    {
        string temp = path + ".tmp";
        File.WriteAllText(temp, content, new UTF8Encoding(false));
        File.Move(temp, path, true);
    }

    public static string BuildMarkdown(ProbeRecord record)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 微信提醒窗口截图与文字识别试验记录（T0.1）");
        sb.AppendLine();
        sb.AppendLine($"- 开始时间：{record.StartedAtLocal}");
        sb.AppendLine($"- 结束时间：{record.EndedAtLocal ?? "(进行中)"}");
        sb.AppendLine($"- 测试标记：{(string.IsNullOrEmpty(record.Label) ? "(无)" : record.Label)}");
        sb.AppendLine($"- 电脑与账户：{record.MachineName} / {record.UserName} / {record.OsVersion}");
        sb.AppendLine($"- 可用的文字识别语言：{record.OcrAvailableLanguages}");
        sb.AppendLine($"- 窗口特征：进程 {record.Config.ProcessName}.exe，类别名以 {record.Config.ClassPrefix} 开头且含 {record.Config.ClassContains}，置顶={record.Config.RequireTopmost}，大小范围 {record.Config.MinWidth}×{record.Config.MinHeight} 到 {record.Config.MaxWidth}×{record.Config.MaxHeight}");
        sb.AppendLine();

        var done = record.Reminders.Where(r => r.DisappearReason != "still_visible").ToList();
        int total = record.Reminders.Count;
        int captureOk = record.Reminders.Count(r => r.CaptureSuccess);
        int ocrOk = record.Reminders.Count(r => r.OcrSuccess);
        var captured = record.Reminders.Where(r => r.CaptureSuccess).ToList();
        sb.AppendLine("## 汇总");
        sb.AppendLine();
        sb.AppendLine($"- 提醒总数：{total}（已消失 {done.Count}，仍在显示 {total - done.Count}）");
        sb.AppendLine($"- 截图成功：{captureOk} / {total}");
        if (captured.Count > 0)
        {
            sb.AppendLine($"- 从发现窗口到完成截图的平均时间：{captured.Average(r => r.CaptureDurationMs):F1} 毫秒（最小 {captured.Min(r => r.CaptureDurationMs):F1}，最大 {captured.Max(r => r.CaptureDurationMs):F1}）");
        }
        sb.AppendLine($"- 文字识别成功：{ocrOk} / {total}");
        var autoGone = done.Where(r => r.DisappearReason == "auto").ToList();
        var clicked = done.Where(r => r.DisappearReason == "clicked").ToList();
        if (autoGone.Count > 0)
            sb.AppendLine($"- 自己消失（未被点击）：{autoGone.Count} 次，显示时长 {autoGone.Average(r => r.VisibleDurationMs ?? 0) / 1000.0:F2} 秒（平均）");
        if (clicked.Count > 0)
            sb.AppendLine($"- 被点击：{clicked.Count} 次，显示时长 {clicked.Average(r => r.VisibleDurationMs ?? 0) / 1000.0:F2} 秒（平均）");
        sb.AppendLine();

        sb.AppendLine("## 每次提醒");
        sb.AppendLine();
        foreach (var r in record.Reminders)
        {
            sb.AppendLine($"### 第 {r.Index} 次提醒（{r.Id}）");
            sb.AppendLine();
            sb.AppendLine($"- 窗口：hwnd=0x{r.Hwnd:X}，类别 {r.ClassName}，标题 \"{r.WindowTitle}\"，位置 ({r.X},{r.Y})，大小 {r.Width}×{r.Height}，扩展样式 [{r.ExStyleFlags}]");
            sb.AppendLine($"- 发现时间：{r.DetectedAtLocal}（{r.DetectedBy}）");
            sb.AppendLine($"- 截图是否成功：{(r.CaptureSuccess ? "成功" : "失败")}，方法 {r.CaptureMethod}；从发现窗口到完成截图 {r.CaptureDurationMs:F1} 毫秒");
            foreach (var a in r.CaptureAttempts)
            {
                sb.AppendLine($"  - 尝试 {a.Method}：接口{(a.ApiOk ? "成功" : "失败")}，空白={a.Blank}，耗时 {a.DurationMs:F1} 毫秒，平均亮度 {a.MeanLuma}，亮度标准差 {a.StdLuma}，颜色数 {a.UniqueColors}{(a.Error != null ? "，错误：" + a.Error : "")}");
            }
            if (r.ImagePath != null) sb.AppendLine($"- 图像文件：{r.ImagePath}");
            sb.AppendLine($"- 文字识别：{(r.OcrSuccess ? "成功" : "失败")}（语言 {r.OcrEngineLanguage}，放大 {r.OcrScale} 倍，耗时 {r.OcrDurationMs:F1} 毫秒，开始于 {r.OcrStartedAtLocal}，发现后 {r.OcrDoneAfterDetectMs:F0} 毫秒完成）{(r.OcrError != null ? "，错误：" + r.OcrError : "")}");
            sb.AppendLine("- 识别出的原始文字：");
            if (r.RawLines.Count == 0) sb.AppendLine("  - （无）");
            foreach (var line in r.RawLines) sb.AppendLine($"  - \"{line}\"");
            sb.AppendLine("- 整理后的文字：");
            if (r.Lines.Count == 0) sb.AppendLine("  - （无）");
            foreach (var line in r.Lines) sb.AppendLine($"  - \"{line}\"");
            sb.AppendLine($"- 分出的发信人：\"{r.Sender}\"");
            sb.AppendLine($"- 分出的摘要：\"{r.Summary.Replace("\n", " / ")}\"");
            sb.AppendLine($"- 消失方式：{ReasonText(r.DisappearReason)}{(r.Clicked && r.ClickAfterDetectMs.HasValue ? $"（发现后 {r.ClickAfterDetectMs:F0} 毫秒在 ({r.ClickPoint}) 点击）" : "")}");
            sb.AppendLine($"- 显示时长：{(r.VisibleDurationMs.HasValue ? (r.VisibleDurationMs.Value / 1000.0).ToString("F2") + " 秒" : "(未消失)")}");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    private static string ReasonText(string reason) => reason switch
    {
        "clicked" => "被点击",
        "auto" => "自己消失",
        "still_visible" => "仍在显示",
        _ => reason,
    };
}
