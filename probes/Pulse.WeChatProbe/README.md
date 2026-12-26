# Pulse.WeChatProbe（T0.1 微信提醒窗口截图与文字识别试验程序）

对照技术方案 4.2、4.4 节和第 9 节 T0.1，在 Windows 上运行：

1. 监视微信（`Weixin.exe`）的提醒窗口：置顶的小窗口，类别名以 `Qt` 开头并包含 `QWindowToolSaveBits`，大小在设定范围内（默认 40×30 到 760×460）。
2. 发现窗口的瞬间截取图像：先用 `PrintWindow`（flags=0）请窗口自己绘制；图像空白或失败时，用 `BitBlt` 复制屏幕上窗口所在区域。实测 Qt 窗口用 `PrintWindow(2)` 会等待约 260 毫秒并得到全黑图像，所以只在其他办法都失败时才试。
3. 把图像双线性放大 2 倍后，用 Windows 自带的文字识别（`Windows.Media.Ocr`，中文和英文）识别，按方案 4.4 节把第一行作为发信人、其余作为摘要。实测 290×152 的原始截图里 OCR 会漏掉第一行较大的文字，放大 2 倍后两行都能正确识别。
4. 记录每次提醒：截图是否成功、从发现窗口到完成截图的毫秒数、识别出的原始文字与整理后的文字、分出的发信人和摘要、它是被点击还是自己消失、显示了多久。

程序只读观察窗口和鼠标左键状态，不发送输入、不改变任何窗口，也不保存图像（除非显式传入 `--save-images`）。

## 运行

```powershell
# 在仓库根目录，用 Windows 上的 .NET 10 SDK 编译
dotnet build probes/Pulse.WeChatProbe/Pulse.WeChatProbe.csproj -c Release

# 运行（记录写到 probes\Pulse.WeChatProbe\bin\Release\net10.0-windows10.0.19041.0\probe-output）
.\probes\Pulse.WeChatProbe\bin\Release\net10.0-windows10.0.19041.0\Pulse.WeChatProbe.exe --out D:\pulse-probe --seconds 1800
```

常用参数（完整列表见 `--help`）：

| 参数 | 说明 |
|---|---|
| `--out <目录>` | 记录输出目录，默认 `./probe-output` |
| `--seconds <秒>` | 运行时长，默认 3600 |
| `--exit-after <次数>` | 记录到指定数量的已消失提醒后自动退出 |
| `--save-images <目录>` | 另外保存每次成功截取的图像（BMP），默认不保存 |
| `--label <文字>` | 这次测试的标记，写进记录 |

## 输出

输出目录里有三个文件：

- `record.json`：所有记录的结构化数据，包含每次截图尝试的统计、每个识别词的坐标等。
- `record.md`：给人和 Reviewer/QA 看的记录，按方案第 9 节 T0.1 的要求逐次列出各项内容。
- `probe.log`：运行日志，包含启动时的微信窗口快照，便于核对窗口特征是否匹配。

## 测试时要注意

- 用另一个微信账号发消息，并让微信主窗口保持最小化（在微信里正打开那个聊天时不会弹出提醒）。
- 每次提醒不要点击，让它自己消失；需要时再安排少数几次点击，用来对比被点击时的显示时长。
- 程序启动时已经显示的窗口会被忽略，不会算作一次提醒。
