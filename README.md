# 近传 NearFile

Windows x64 与 Android 8.0 及以上设备之间的局域网文件工具。由电脑操作文件，手机负责授权共享目录、配对和管理电脑。无需账号和中转服务器。

## 开始使用

1. 解压 `dist/NearFile-win-x64.zip`，打开 `NearFile/NearFile.exe`。请保留旁边的 DLL、配置文件和 runtime 文件夹。
2. 在手机上安装 `dist/NearFile.apk`。打开「近传」，选择手机本地的共享文件夹并允许读写。建议先建一个空目录。所有已配对电脑在共享期间都能访问该目录及其子目录。
3. 手机和电脑连入同一局域网。手机点「附近的电脑」中的电脑，电脑点「添加设备」，核对设备名和地址，输入手机上的 6 位验证码。验证码有效期两分钟，输错后请从手机重新发起。
4. 下次打开电脑端时，已配对且正在共享的手机会自动回连。手机端可以「停止共享」，重启手机或服务退出后需重新「开始共享」。更换共享目录会中断当前传输。

## 文件操作

| 操作 | 在 Windows 上的用法 |
| --- | --- |
| 查看手机文件 | 双击或 Enter 进入文件夹，点路径或 Backspace 返回，F5 刷新 |
| 传到手机 | 从资源管理器拖入空白处或目标文件夹行，也可以在资源管理器复制后，在近传按 Ctrl+V |
| 传到电脑 | 从近传拖到资源管理器，或在近传按 Ctrl+C，等底部显示已复制后，在资源管理器按 Ctrl+V |
| 多选 | Ctrl 或 Shift 点击，Ctrl+A 全选。文件夹会递归复制，保留空目录 |
| 删除设备 | 电脑点垃圾桶图标或离线页的「删除设备」。手机点已配对的电脑，进入详情后选择「删除设备」 |

手机删除配对后会立即断开，电脑端可能仍显示离线记录，可以在电脑删除。电脑删除时会通知在线手机，离线手机下次连接会清除失效凭据。删除设备不删除已传输的文件。

## 边界和排查

- Android 使用系统目录选择器 (SAF)，仅能访问授权目录。系统禁止选择的存储根目录和其他应用私有目录不可访问。请选本地存储，云盘提供商可能自行联网。重名文件由存储提供商另建副本，Windows 不支持的文件名字符会被替换。
- 首次配对应使用可信网络。使用 UDP 43582 广播发现，TLS over TCP 43582 传输。设备名和电脑证书指纹随发现响应公开，初次发现依赖所在网络的可信性。后续连接核对证书指纹和随机配对凭据。电脑使用当前用户的 DPAPI 保护本地凭据，手机使用应用私有存储。
- 找不到电脑时检查局域网广播、访客网络隔离、VPN 和 Windows 专用网络防火墙规则。不要将端口映射到公网。锁屏后断线时检查手机的后台运行限制。请以普通用户身份启动近传，以免系统阻止跨权限拖放。
- 从手机复制和拖出时，会先在 `%LOCALAPPDATA%\NearFile\Transfers` 暂存完整文件。请预留空间。启动时清理超过一天的暂存批次。等待大文件下载时，资源管理器可能短暂停顿。传输中断后请刷新并重试，不支持断点续传，已完成的项目会保留。上传跳过链接的做法可能造成漏传，因此遇到 Windows 重解析点会报错停止。
- 当前 APK 使用开发签名，面向本地调试。发布前应使用独立保管的正式签名密钥。保留本机 `.tools/nearfile-debug.jks` 才能覆盖安装同签名开发版。

## 构建与测试

在 Windows x64 上安装 JDK 17，确保 `java`、`javac`、`keytool`、`jar` 在 PATH 内。使用 PowerShell 7 从工程根目录运行。首次构建会下载并校验 .NET 10 SDK、Android Platform 35 和 Build Tools 35 到 `.tools`。使用 Android SDK 前请确认接受其[许可条款](https://developer.android.com/studio/terms)。

```powershell
./build.ps1
```

如已有 SDK，可分别执行以下命令。

```powershell
./desktop/build.ps1
./android/build.ps1 -Tools "$env:ANDROID_HOME/build-tools/35.0.0" -Platform "$env:ANDROID_HOME/platforms/android-35"
dotnet run --project tests
```

自动检查覆盖 Windows 文件名、延迟渲染的 CF_HDROP 文件列表、TLS 配对、错误验证码、凭据持久化、重连、删除和拒绝旧凭据。测试使用临时目录和回环地址。

真机往返测试需要先退出桌面程序，手机只共享专门的测试目录，确保只有一台已连接手机。执行下列命令后按提示配对。此测试复用当前 Windows 用户的近传配对信息，会在手机共享目录生成以「近传测试-」开头的文件夹，测试后可自行清理。

```powershell
./.tools/sdk10/dotnet.exe run --project tests -- --phone
```

源码入口为 `desktop/MainWindow.xaml`、`desktop/Hub.cs` 和 `android/src/app/nearby/Main.java`。网络协议由 `desktop/Wire.cs` 和 `android/src/app/nearby/Link.java` 实现，Android 文档访问集中在 `Tree.java`。
