# 生成证书、打包和安装 MSIX（T0.2）

本文说明怎样把 `src/Pulse.App` 打包成签名的 MSIX 安装包并在 Windows 上安装。所有命令都在 Windows 上执行（第 2 步生成证书在 WSL 里用 openssl 执行）。

## 1. 准备

- Windows 11，已安装 .NET 10 SDK（`dotnet --version` 显示 10.x）。
- 本机的 PowerShell 禁止运行 `.ps1` 脚本文件，所以下面只用 `cmd.exe` 批处理、`dotnet` 和 `certutil`，不执行 PowerShell 脚本文件。

## 2. 生成自签名证书（在 WSL 里执行一次）

```bash
packaging/make-cert.sh
```

输出到 `artifacts/certs/`：

- `pulse-dev.pfx`：签名用的证书和私钥，密码默认 `pulse-dev`。**不要提交到仓库**（`.gitignore` 已忽略 `*.pfx`）。
- `pulse-dev-cert.cer`：安装前需要信任的证书。
- `pulse-dev-key.pem`、`pulse-dev-cert.pem`：openssl 的中间文件。

证书主题是 `CN=Pulse Dev`，必须与 `packaging/Package.appxmanifest` 里的 `Publisher="CN=Pulse Dev"` 完全一致。以后改用正式证书时，把清单里的 `Publisher` 改成证书主题即可。

## 3. 打包并签名（在 Windows 上执行）

```bat
cd <仓库目录>
packaging\build-msix.cmd
```

脚本依次做五件事：

1. `dotnet restore packaging\PackagingTools.csproj`：从 NuGet 还原 `Microsoft.Windows.SDK.BuildTools`，提供 `MakeAppx.exe` 和 `SignTool.exe`（本机没有安装 Windows SDK 或 Visual Studio）。
2. `dotnet publish src\Pulse.App\Pulse.App.csproj -c Release -r win-x64 --self-contained true -o artifacts\publish`：发布自包含的 Windows x64 程序。
3. 把发布结果、`packaging\Package.appxmanifest`（复制为 `AppxManifest.xml`）和 `packaging\Assets` 放进 `artifacts\layout`。
4. `MakeAppx.exe pack /d artifacts\layout /p artifacts\pulse.msix /o`：生成 MSIX。
5. `SignTool.exe sign /fd SHA256 /f artifacts\certs\pulse-dev.pfx /p pulse-dev artifacts\pulse.msix`：签名。

也可以用参数指定证书和密码：`packaging\build-msix.cmd <pfx 路径> <密码>`。

## 4. 信任证书并安装

不需要开启开发者模式，但必须先让 Windows 信任这个证书。

**当前用户（不需要管理员）**：

```bat
certutil -user -addstore TrustedPeople artifacts\certs\pulse-dev-cert.cer
```

如果安装时仍然报证书不受信任（0x800B0109），改用管理员账户把证书放进本机的 TrustedPeople：

```bat
certutil -addstore TrustedPeople artifacts\certs\pulse-dev-cert.cer
```

**安装**：

```bat
powershell -NoProfile -Command "Add-AppxPackage 'artifacts\pulse.msix'"
```

或者在文件资源管理器里双击 `artifacts\pulse.msix`。

安装后从“开始”菜单启动 **pulse 验证程序**。卸载：

```bat
powershell -NoProfile -Command "Get-AppxPackage Pulse.App | Remove-AppxPackage"
```

## 5. 验证读取通知的权限

1. 第一次启动时，系统会弹出“是否允许 pulse 验证程序读取通知”的授权窗口。
2. 选择“允许”后，状态显示“已允许”；点“发送一条测试通知”，再点“读取当前通知”，列表里应出现一条来自“pulse 验证程序”的通知，显示标题和正文。
3. 要验证“已被拒绝”：在“设置 > 系统 > 通知”里找到“pulse 验证程序”并关闭读取权限（或重置应用后重新选择“拒绝”），重新启动程序，状态应显示“已被拒绝”。

## 6. 已知限制

- 这台开发电脑已经开启开发者模式。未开启开发者模式时的安装验证方式见第 4 节（依赖受信任的证书），还需要在未开启开发者模式的普通账户上实际验证。
- 自签名证书只适合开发和个人使用；正式分发需要购买代码签名证书，或按第 2 步更换证书主题后重新打包。
