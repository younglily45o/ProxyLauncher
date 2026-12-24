# ChatGPT 代理启动器

一个免安装的 Windows x64 小工具，让 Microsoft Store 版 ChatGPT 使用你指定的本地代理。启动器只为新启动的 ChatGPT 进程设置代理参数和环境变量，其他应用继续沿用原有设置。

## 开始使用

1. [下载 ChatGPTProxyLauncher.exe](./ChatGPTProxyLauncher.exe)（在 GitHub 文件页点击 **Download raw file**），启动本机的 HTTP 或混合代理，例如 FlClash。
2. 如果 ChatGPT 已打开，先保存工作并等待正在运行的任务完成。
3. 双击启动器，选择代理模式：
   - **自动读取系统代理**：读取当前 Windows 用户的代理设置。若启用了 PAC 自动配置脚本，会尝试解析访问 OpenAI API 时使用的本地代理。
   - **手动端口**：输入本机 HTTP 或混合代理的监听端口，范围为 1–65535。例如输入 `7890`，ChatGPT 将使用 `http://127.0.0.1:7890`。
4. 如果 ChatGPT 尚未运行，点击 **用代理启动 ChatGPT**；如果已经打开，点击 **重启 ChatGPT** 来应用所选端口。两种操作都会先检测代理。在 ChatGPT 中发送一条消息，查看启动器的连接记录。

启动器会在正常关闭时保存所选模式和手动端口。下次需要使用代理时，仍从启动器打开 ChatGPT。修改端口后，点击 **重启 ChatGPT** 即可应用新设置。代理检测失败时，启动器会保留当前实例。重启时会先请求正常退出；如果 8 秒后进程仍在运行，启动器会询问是否强制关闭。选择“否”会取消重启。

## 怎么判断代理是否生效？

| 界面提示 | 含义 |
| --- | --- |
| 代理检测通过 | 指定端口接受了前往 `api.openai.com:443` 的 HTTP CONNECT 请求。此检查不需要登录或提供 API 密钥。 |
| 最近观察到进程连接所选端口 | 启动器在 Windows TCP 连接表中，观察到了 ChatGPT 安装目录内某个进程到该代理的已建立连接。 |
| 尚未观察到连接 | 核对端口，确认从启动器重开了 ChatGPT，然后发一条新消息。连接采样可能错过很短的请求。 |

连接记录用于验证已观察到的请求。这个工具不设置防火墙规则，不能保证代理断开时阻止应用的所有直连。

## 运行要求与常见问题

- **适用环境**：Windows x64、Windows PowerShell、.NET Framework，以及可从当前用户的应用清单定位到的 Microsoft Store 版 ChatGPT。当前实现识别 `OpenAI.Codex` 包中的 Chromium 桌面客户端。
- **自动模式没有识别到端口**：确认 Windows 已启用本地代理，或切换到手动模式，填写代理软件显示的 HTTP 或混合端口。仅提供 SOCKS 服务的端口不适用。
- **系统代理在另一台机器上**：本工具面向本机回环地址。手动模式连接 `127.0.0.1`，远程主机上的端口需要先映射到本机。
- **清除偏好**：关闭启动器后删除 `%LOCALAPPDATA%\ChatGPTProxyLauncher\port.txt`，下次启动会恢复默认设置。

## 从源码编译

在包含 [ChatGPTProxyLauncher.cs](./ChatGPTProxyLauncher.cs) 的目录打开 PowerShell，用 .NET Framework 自带的 64 位 C# 编译器运行：

```powershell
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 /out:ChatGPTProxyLauncher.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll ChatGPTProxyLauncher.cs
```

也可以在 PowerShell 执行只读自检。以下两条命令分别检测系统代理和指定端口，不会启动 ChatGPT：

```powershell
.\ChatGPTProxyLauncher.exe --check | Out-Host
.\ChatGPTProxyLauncher.exe --check 7890 | Out-Host
```

## 许可证

ChatGPT 代理启动器采用 [MIT License](./LICENSE)，版权归 younglily45o 所有。
