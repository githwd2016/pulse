using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Windows.Media.Ocr;

namespace Pulse.WeChatProbe;

internal sealed class OcrWork
{
    public ReminderRecord Record { get; init; } = null!;
    public byte[] Pixels { get; init; } = Array.Empty<byte>();
    public int Width { get; init; }
    public int Height { get; init; }
    public long CapturedTs { get; init; }
}

internal static class Program
{
    private const uint PM_REMOVE = 0x0001;
    private const uint QS_ALLINPUT = 0x04FF;

    private static ProbeOptions _opts = new();
    private static ProbeRecord _record = new();
    private static RecordWriter _writer = null!;
    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, ReminderRecord> Active = new();
    private static readonly HashSet<IntPtr> IgnoredExisting = new();
    private static readonly Dictionary<uint, string> ProcNames = new();
    private static readonly Channel<OcrWork> OcrQueue = Channel.CreateUnbounded<OcrWork>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });

    private static int _counter;
    private static int _finalized;
    private static long _startTs;
    private static string _logPath = "";
    private static readonly object LogGate = new();
    private static Native.WinEventDelegate? _winEventCallback;

    private static int Main(string[] args)
    {
        _opts = ProbeOptions.Parse(args);
        try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }

        Native.SetProcessDpiAwarenessContext(Native.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        string outDir = Path.GetFullPath(_opts.OutDir);
        Directory.CreateDirectory(outDir);
        _logPath = Path.Combine(outDir, "probe.log");

        _record = new ProbeRecord
        {
            Label = _opts.Label,
            StartedAtLocal = NowLocal(),
            StartedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            MachineName = Environment.MachineName,
            UserName = Environment.UserName,
            OsVersion = Environment.OSVersion.VersionString,
            OcrAvailableLanguages = OcrService.DescribeAvailableLanguages(),
            Config = _opts,
        };
        _writer = new RecordWriter(_record, outDir);

        Log("=== Pulse.WeChatProbe 开始 ===");
        Log($"输出目录: {outDir}");
        Log($"进程={_opts.ProcessName}.exe，类别名以 {_opts.ClassPrefix} 开头且含 {_opts.ClassContains}，置顶={_opts.RequireTopmost}，大小 {_opts.MinWidth}×{_opts.MinHeight} ~ {_opts.MaxWidth}×{_opts.MaxHeight}");
        Log($"完整扫描间隔 {_opts.PollIntervalMs} ms，鼠标检查间隔 {_opts.TickMs} ms，运行时长 {_opts.DurationSeconds} s，退出条件 exit-after={_opts.ExitAfter}");
        Log($"可用的文字识别语言: {_record.OcrAvailableLanguages}");
        Log($"Weixin 进程: {string.Join(", ", GetProcessIdsByName(_opts.ProcessName))}");
        LogWeixinWindowsSnapshot();

        // OCR 工作线程：串行处理识别，不阻塞窗口发现和截图。
        var ocrTask = Task.Run(OcrWorkerAsync);

        // 启动时已经可见的候选窗口不当作新提醒（对应 E3 的思路）。
        Native.EnumWindows((h, l) =>
        {
            if (TryDescribe(h, out _)) IgnoredExisting.Add(h);
            return true;
        }, IntPtr.Zero);
        if (IgnoredExisting.Count > 0)
        {
            Log($"启动时已存在的候选窗口 {IgnoredExisting.Count} 个，将忽略: {string.Join(", ", IgnoredExisting.Select(h => "0x" + h.ToInt64().ToString("X")))}");
        }

        _winEventCallback = OnWinEvent;
        IntPtr hook1 = Native.SetWinEventHook(
            Native.EVENT_OBJECT_CREATE, Native.EVENT_OBJECT_HIDE,
            IntPtr.Zero, _winEventCallback, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        IntPtr hook2 = Native.SetWinEventHook(
            0x800B, 0x800B, // EVENT_OBJECT_LOCATIONCHANGE
            IntPtr.Zero, _winEventCallback, 0, 0,
            Native.WINEVENT_OUTOFCONTEXT | Native.WINEVENT_SKIPOWNPROCESS);
        Log($"WinEvent 回调已安装: 0x{hook1.ToInt64():X}, 0x{hook2.ToInt64():X}");

        _startTs = Stopwatch.GetTimestamp();
        long lastPollTs = 0;
        bool prevMouseDown = false;
        _writer.Save();

        while (true)
        {
            PumpMessages();

            long nowTs = Stopwatch.GetTimestamp();

            // 左键按下时检查是否落在某个正在显示的提醒窗口内，用来区分“被点击”和“自己消失”。
            bool down = (Native.GetAsyncKeyState(Native.VK_LBUTTON) & 0x8000) != 0;
            if (down && !prevMouseDown) CheckClick(nowTs);
            prevMouseDown = down;

            if (Ms(nowTs - lastPollTs) >= _opts.PollIntervalMs)
            {
                lastPollTs = nowTs;
                PollWindows();
            }

            if (_opts.DurationSeconds > 0 && Ms(nowTs - _startTs) >= _opts.DurationSeconds * 1000.0)
            {
                Log($"已到运行时长 {_opts.DurationSeconds} 秒，结束。");
                break;
            }
            if (_opts.ExitAfter > 0 && Volatile.Read(ref _finalized) >= _opts.ExitAfter)
            {
                Log($"已记录 {_opts.ExitAfter} 次消失的提醒，结束。");
                break;
            }

            Native.MsgWaitForMultipleObjects(0, null, false, (uint)_opts.TickMs, QS_ALLINPUT);
        }

        if (hook1 != IntPtr.Zero) Native.UnhookWinEvent(hook1);
        if (hook2 != IntPtr.Zero) Native.UnhookWinEvent(hook2);

        // 结束时仍在显示的提醒记为 still_visible。
        foreach (var hwnd in Active.Keys.ToList())
        {
            FinalizeReminder(hwnd, "still_visible", "end");
        }

        OcrQueue.Writer.TryComplete();
        try
        {
            ocrTask.Wait(TimeSpan.FromSeconds(30));
        }
        catch (Exception ex)
        {
            Log("等待文字识别结束出错: " + ex.Message);
        }

        lock (Gate)
        {
            _record.EndedAtLocal = NowLocal();
            _writer.Save();
        }
        Log($"=== 结束：共记录 {_record.Reminders.Count} 次提醒 ===");
        return 0;
    }

    private static async Task OcrWorkerAsync()
    {
        var engine = OcrService.CreateEngine(_opts.OcrLanguage);
        if (engine == null)
        {
            Log("没有可用的文字识别引擎（未安装中文识别语言包？）。截图仍会记录，识别结果为空。");
        }
        else
        {
            Log($"文字识别引擎语言: {engine.RecognizerLanguage.LanguageTag}，最大图像尺寸 {OcrEngine.MaxImageDimension}");
        }

        await foreach (var work in OcrQueue.Reader.ReadAllAsync())
        {
            string startedLocal = NowLocal();
            OcrOutcome outcome;
            if (engine == null)
            {
                outcome = new OcrOutcome { Error = "没有可用的文字识别引擎", EngineLanguage = "" };
            }
            else
            {
                outcome = await OcrService.RecognizeAsync(engine, work.Pixels, work.Width, work.Height, _opts.OcrScale);
            }
            long doneTs = Stopwatch.GetTimestamp();

            lock (Gate)
            {
                var r = work.Record;
                r.OcrStartedAtLocal = startedLocal;
                r.OcrDurationMs = Math.Round(outcome.DurationMs, 1);
                r.OcrSuccess = outcome.Success;
                r.OcrEngineLanguage = outcome.EngineLanguage;
                r.OcrScale = outcome.Scale;
                r.RawLines = outcome.RawLines;
                r.Lines = outcome.Lines;
                r.LineWords = outcome.LineWords;
                r.Sender = outcome.Sender;
                r.Summary = outcome.Summary;
                r.OcrError = outcome.Error;
                r.OcrDoneAfterDetectMs = Math.Round(Ms(doneTs - r.DetectedTs), 1);
                _writer.Save();
            }
            Log($"  {work.Record.Id} OCR {(outcome.Success ? "成功" : "失败")}，耗时 {outcome.DurationMs:F1} ms（发现后 {Ms(doneTs - work.Record.DetectedTs):F0} ms）；发信人=\"{outcome.Sender}\" 摘要=\"{outcome.Summary.Replace("\n", " / ")}\"；原始行=[{string.Join(" | ", outcome.RawLines)}]");
        }
    }

    private static void PumpMessages()
    {
        while (Native.PeekMessage(out var msg, IntPtr.Zero, 0, 0, PM_REMOVE))
        {
            Native.TranslateMessage(ref msg);
            Native.DispatchMessage(ref msg);
        }
    }

    private static void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != Native.OBJID_WINDOW || hwnd == IntPtr.Zero) return;
        switch (eventType)
        {
            case Native.EVENT_OBJECT_SHOW:
                HandleShow(hwnd, "event-show");
                break;
            case 0x800B: // EVENT_OBJECT_LOCATIONCHANGE
                if (!Active.ContainsKey(hwnd) && !IgnoredExisting.Contains(hwnd))
                {
                    HandleShow(hwnd, "event-location");
                }
                break;
            case Native.EVENT_OBJECT_HIDE:
            case Native.EVENT_OBJECT_DESTROY:
                HandleGone(hwnd, eventType == Native.EVENT_OBJECT_HIDE ? "event-hide" : "event-destroy");
                break;
        }
    }

    private static readonly HashSet<string> UnmatchedLogged = new();

    private static void PollWindows()
    {
        var candidates = new HashSet<IntPtr>();
        var unmatched = new List<string>();
        Native.EnumWindows((h, l) =>
        {
            if (TryDescribe(h, out _))
            {
                candidates.Add(h);
                return true;
            }
            if (IsVisibleTargetProcessWindow(h, out var sig)) unmatched.Add(sig);
            return true;
        }, IntPtr.Zero);
        foreach (var sig in unmatched)
        {
            if (UnmatchedLogged.Add(sig))
            {
                Log("未匹配的 " + _opts.ProcessName + " 窗口（不符合窗口特征，未当作提醒）: " + sig);
            }
        }

        foreach (var h in candidates)
        {
            if (!Active.ContainsKey(h) && !IgnoredExisting.Contains(h))
            {
                HandleShow(h, "poll");
            }
        }

        foreach (var h in IgnoredExisting.Where(h => !candidates.Contains(h)).ToList())
        {
            IgnoredExisting.Remove(h);
        }

        foreach (var h in Active.Keys.ToList())
        {
            if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h))
            {
                HandleGone(h, "poll");
            }
        }
    }

    private static void HandleShow(IntPtr hwnd, string source)
    {
        if (!TryDescribe(hwnd, out var info)) return;

        ReminderRecord rec;
        long detectedTs = Stopwatch.GetTimestamp();
        lock (Gate)
        {
            if (Active.ContainsKey(hwnd) || IgnoredExisting.Contains(hwnd)) return;
            int index = ++_counter;
            rec = new ReminderRecord
            {
                Index = index,
                Id = $"r{index:00}",
                Hwnd = hwnd.ToInt64(),
                ProcessName = info.ProcessName,
                ClassName = info.ClassName,
                WindowTitle = Native.GetWindowTitle(hwnd),
                ExStyleFlags = Native.DescribeExStyle(info.ExStyle),
                X = info.Rect.Left,
                Y = info.Rect.Top,
                Width = info.Rect.Width,
                Height = info.Rect.Height,
                DetectedAtLocal = NowLocal(),
                DetectedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                DetectedBy = source,
                DetectedTs = detectedTs,
            };
            Active[hwnd] = rec;
            _record.Reminders.Add(rec);
        }

        // 发现后立刻截图（在发现线程上同步完成，不经过队列）。
        long captureStartTs = Stopwatch.GetTimestamp();
        var capture = Capture.CaptureWindow(hwnd, info.Rect);
        long captureDoneTs = Stopwatch.GetTimestamp();

        string? imagePath = null;
        if (capture.Success && !string.IsNullOrWhiteSpace(_opts.SaveImagesDir))
        {
            try
            {
                string imgDir = Path.GetFullPath(_opts.SaveImagesDir!);
                Directory.CreateDirectory(imgDir);
                string stamp = DateTime.Now.ToString("HHmmssfff");
                imagePath = Path.Combine(imgDir, $"{rec.Id}-{stamp}-hwnd{hwnd.ToInt64():X}.bmp");
                Capture.SaveBmp(imagePath, capture.Pixels, capture.Width, capture.Height);
            }
            catch (Exception ex)
            {
                Log($"  {rec.Id} 保存图像失败: {ex.Message}");
            }
        }

        lock (Gate)
        {
            rec.CaptureStartAfterDetectMs = Math.Round(Ms(captureStartTs - detectedTs), 1);
            rec.CaptureDurationMs = Math.Round(Ms(captureDoneTs - detectedTs), 1);
            rec.CaptureSuccess = capture.Success;
            rec.CaptureMethod = capture.Method;
            rec.CaptureAttempts = capture.Attempts;
            rec.ImagePath = imagePath;
            _writer.Save();
        }

        Log($"发现 {rec.Id}（{source}）：hwnd=0x{hwnd.ToInt64():X} 类别={info.ClassName} 大小={info.Rect.Width}×{info.Rect.Height} 位置=({info.Rect.Left},{info.Rect.Top}) 样式=[{rec.ExStyleFlags}]；截图{(capture.Success ? "成功" : "失败")} 方法={capture.Method} 发现→完成 {rec.CaptureDurationMs:F1} ms");

        if (capture.Success)
        {
            OcrQueue.Writer.TryWrite(new OcrWork
            {
                Record = rec,
                Pixels = capture.Pixels,
                Width = capture.Width,
                Height = capture.Height,
                CapturedTs = captureDoneTs,
            });
        }
    }

    private static void HandleGone(IntPtr hwnd, string source)
    {
        bool removedIgnored = false;
        lock (Gate)
        {
            if (IgnoredExisting.Remove(hwnd)) removedIgnored = true;
        }
        if (removedIgnored) return;
        if (!Active.ContainsKey(hwnd)) return;
        FinalizeReminder(hwnd, null, source);
    }

    private static void FinalizeReminder(IntPtr hwnd, string? forcedReason, string source)
    {
        ReminderRecord? rec;
        lock (Gate)
        {
            if (!Active.TryGetValue(hwnd, out rec)) return;
            Active.Remove(hwnd);
            long nowTs = Stopwatch.GetTimestamp();
            rec.DisappearedAtLocal = NowLocal();
            rec.VisibleDurationMs = Math.Round(Ms(nowTs - rec.DetectedTs), 1);
            rec.DisappearReason = forcedReason ?? (rec.Clicked ? "clicked" : "auto");
            rec.DisappearDetectedBy = source;
            _writer.Save();
            Interlocked.Increment(ref _finalized);
        }
        Log($"{rec.Id} 消失（{source}）：{(rec.DisappearReason == "clicked" ? "被点击" : rec.DisappearReason == "auto" ? "自己消失" : "结束时仍在显示")}，显示 {rec.VisibleDurationMs / 1000.0:F2} 秒");
    }

    private static void CheckClick(long nowTs)
    {
        if (!Native.GetCursorPos(out var pt)) return;
        lock (Gate)
        {
            foreach (var rec in Active.Values)
            {
                if (rec.Clicked) continue;
                if (pt.X >= rec.X && pt.X < rec.X + rec.Width && pt.Y >= rec.Y && pt.Y < rec.Y + rec.Height)
                {
                    rec.Clicked = true;
                    rec.ClickAfterDetectMs = Math.Round(Ms(nowTs - rec.DetectedTs), 1);
                    rec.ClickPoint = $"{pt.X},{pt.Y}";
                    Log($"{rec.Id} 检测到点击：({pt.X},{pt.Y})，发现后 {rec.ClickAfterDetectMs:F0} ms");
                }
            }
        }
    }

    private sealed class WindowInfo
    {
        public string ProcessName { get; set; } = "";
        public string ClassName { get; set; } = "";
        public int ExStyle { get; set; }
        public Native.RECT Rect { get; set; }
    }

    private static bool IsVisibleTargetProcessWindow(IntPtr hwnd, out string signature)
    {
        signature = "";
        if (hwnd == IntPtr.Zero) return false;
        if (Native.GetAncestor(hwnd, Native.GA_ROOT) != hwnd) return false;
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        if (!string.Equals(GetProcessName(pid), _opts.ProcessName, StringComparison.OrdinalIgnoreCase)) return false;
        string cls = Native.GetClassName(hwnd);
        int ex = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        Native.GetWindowRect(hwnd, out var r);
        signature = $"hwnd=0x{hwnd.ToInt64():X} class={cls} size={r.Width}x{r.Height} flags=[{Native.DescribeExStyle(ex)}]";
        return true;
    }

    private static bool TryDescribe(IntPtr hwnd, out WindowInfo info)
    {
        info = new WindowInfo();
        if (hwnd == IntPtr.Zero) return false;
        if (Native.GetAncestor(hwnd, Native.GA_ROOT) != hwnd) return false;
        if (!Native.IsWindowVisible(hwnd) || Native.IsIconic(hwnd)) return false;

        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        string procName = GetProcessName(pid);
        if (!string.Equals(procName, _opts.ProcessName, StringComparison.OrdinalIgnoreCase)) return false;

        string className = Native.GetClassName(hwnd);
        if (!className.StartsWith(_opts.ClassPrefix, StringComparison.Ordinal)) return false;
        if (!className.Contains(_opts.ClassContains, StringComparison.Ordinal)) return false;

        int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        if (_opts.RequireTopmost && (exStyle & Native.WS_EX_TOPMOST) == 0) return false;
        if (_opts.ExcludeAppWindow && (exStyle & Native.WS_EX_APPWINDOW) != 0) return false;

        if (!Native.GetWindowRect(hwnd, out var rect)) return false;
        int w = rect.Width, h = rect.Height;
        if (w < _opts.MinWidth || w > _opts.MaxWidth || h < _opts.MinHeight || h > _opts.MaxHeight) return false;

        int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
        int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        int vw = Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN);
        int vh = Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN);
        if (rect.Right <= vx || rect.Left >= vx + vw || rect.Bottom <= vy || rect.Top >= vy + vh) return false;

        info = new WindowInfo
        {
            ProcessName = procName,
            ClassName = className,
            ExStyle = exStyle,
            Rect = rect,
        };
        return true;
    }

    private static string GetProcessName(uint pid)
    {
        if (ProcNames.TryGetValue(pid, out var name)) return name;
        try
        {
            using var p = Process.GetProcessById((int)pid);
            name = p.ProcessName;
        }
        catch
        {
            name = "?";
        }
        ProcNames[pid] = name;
        return name;
    }

    private static List<int> GetProcessIdsByName(string name)
    {
        var ids = new List<int>();
        foreach (var p in Process.GetProcessesByName(name))
        {
            try { ids.Add(p.Id); } catch { }
            p.Dispose();
        }
        return ids;
    }

    private static void LogWeixinWindowsSnapshot()
    {
        var lines = new List<string>();
        Native.EnumWindows((h, l) =>
        {
            Native.GetWindowThreadProcessId(h, out uint pid);
            string pname = GetProcessName(pid);
            if (!string.Equals(pname, _opts.ProcessName, StringComparison.OrdinalIgnoreCase)) return true;
            bool visible = Native.IsWindowVisible(h);
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            Native.GetWindowRect(h, out var r);
            lines.Add($"  hwnd=0x{h.ToInt64():X} class={Native.GetClassName(h)} visible={visible} iconic={Native.IsIconic(h)} size={r.Width}x{r.Height} at=({r.Left},{r.Top}) flags=[{Native.DescribeExStyle(ex)}] title=\"{Native.GetWindowTitle(h)}\"");
            return true;
        }, IntPtr.Zero);
        Log($"当前 {_opts.ProcessName} 顶层窗口快照（{lines.Count} 个）:");
        foreach (var line in lines) Log(line);
    }

    private static string NowLocal()
    {
        return DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz");
    }

    private static double Ms(long ticks)
    {
        return ticks * 1000.0 / Stopwatch.Frequency;
    }

    private static void Log(string message)
    {
        string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
        try { Console.WriteLine(line); } catch { }
        lock (LogGate)
        {
            try { File.AppendAllText(_logPath, line + Environment.NewLine, new UTF8Encoding(false)); } catch { }
        }
    }
}
