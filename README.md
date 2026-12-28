# 近传 NearFile

Windows x64 与 Android 8.0 及以上设备之间的局域网文件工具。由电脑操作文件，手机负责授权共享目录、配对和管理电脑。无需账号和中转服务器。

## 开始使用

1. 解压 `dist/NearFile-win-x64.zip`，打开 `NearFile/NearFile.exe`。请保留旁边的 DLL、配置文件和 runtime 文件夹。
2. 在手机上安装 `dist/NearFile.apk`。打开「近传」，选择手机本地的共享文件夹，或点击「共享相册」。可以同时开启两项。所有已配对电脑在共享期间都能访问你启用的内容。
3. 手机和电脑连入同一局域网。手机点「附近的电脑」中的电脑，电脑点「添加设备」，核对设备名和地址，输入手机上的 6 位验证码。验证码有效期两分钟，输错后请从手机重新发起。
4. 下次打开电脑端时，已配对且正在共享的手机会自动回连。手机端可以「停止共享」，重启手机或服务退出后需重新「开始共享」。更换共享目录或开关相册会重新连接，请等当前传输结束再操作。

## 手机上的电脑列表

「我的电脑」保留已配对的设备。「附近的电脑」列出当前发现的未配对设备。点击「我的电脑」右侧的刷新图标会重新探测已知地址并搜索局域网，约 3 秒后结束刷新。刷新不会主动断开现有连接。

| 状态 | 含义 |
| --- | --- |
| 已连接 | 手机与电脑已建立传输连接 |
| 待连接 | 局域网中发现了这台电脑，尚未建立传输连接。已配对设备在开启共享后会自动连接 |
| 离线 | 已配对的电脑当前不可达，配对记录仍然保留 |

正常关闭桌面端时，手机收到断开通知就会更新状态。网络突然中断时，确认离线需要等待探测和心跳超时。未配对设备不再响应后会从附近列表移除。列表为空时，约 9 秒后提示「暂未发现附近的电脑」，后台仍会继续发现设备。

## 锁屏共享

开启共享期间，手机通过前台服务、CPU 部分唤醒锁和 Wi-Fi 锁维持连接，屏幕可以正常熄灭。广播受限时，手机还会使用上次验证过的电脑地址尝试重连，并再次校验证书。锁屏后已配对的电脑仍能访问共享内容。后台运行会增加耗电，用完请点击「停止共享」释放资源。

部分系统会在锁屏后冻结应用，连前台服务和唤醒锁也会失效。在 iQOO / vivo 上可到「设置 → 电池 → 后台耗电管理 → 近传」，允许后台高耗电。其他机型可在应用信息中将电池用量设为不受限制。系统强制停止应用、断开 Wi-Fi 或重启手机后，可能需要重新打开近传并开始共享。

## 相册

- 两端请同时更新到支持相册的版本，原有配对可保留。手机「共享相册」默认关闭。Android 14 及以上可以只授权选中的照片和视频，在「重新选择」中调整。点击「关闭相册」会停止相册共享，系统授权可在手机设置中撤销。如果共享文件夹本身包含照片或视频，该目录仍按文件夹权限开放。
- Windows 端点击设备名称旁的「相册」。从「全部相册」选一个相册，或按「全部 / 照片 / 视频」筛选。相册来自 Android 本机媒体库，同名相册会合并，按拍摄时间或修改时间倒序排列。每页最多 40 项，Ctrl+A 选中当前页，F5 刷新。暂不支持超过 20 万项的媒体库。
- 双击或按 Enter 打开预览。照片使用手机生成的预览图，放大上限受预览图分辨率限制。视频先下载到临时目录，再通过 Windows 解码播放。系统缺少解码器时仍可复制文件。
- 预览自动读取 MP4、MOV 等视频的轨道旋转标记。照片和视频均可用工具栏、R 或 Shift+R 向右或向左旋转 90°，不会修改原文件。
- F11 切换全屏，Esc 先退出全屏，再关闭预览。全屏工具栏会自动隐藏，移动鼠标可再次显示。双击视频也可切换全屏，空格播放或暂停。
- 照片可用滚轮、加减键或工具栏缩放，按住左键拖动查看细节。双击照片在放大与适应窗口间切换，按 0 恢复适应窗口。100% 表示适应窗口的大小。
- 从相册多选并拖出，或按 Ctrl+C 等待复制完成，在资源管理器中按 Ctrl+V。传输使用 Android 返回的媒体文件，不使用缩略图。系统可能按权限隐去位置等元数据。
- 从资源管理器拖入或粘贴图片和视频文件，也可以点「导入相册」。Android 10 及以上统一写入 `DCIM/近传/`，即使当前筛选了其他相册也会写入此处。更早系统使用默认媒体目录。相册不接收文件夹，传整个目录可使用「文件」页。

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

自动检查覆盖 Windows 文件名、延迟渲染的 CF_HDROP 文件列表、视频轨道方向、TLS 配对、错误验证码、凭据持久化、重连、删除和拒绝旧凭据。测试使用临时目录和回环地址。可附加本地 MP4 路径输出其旋转元数据。

锁屏验证时先退出桌面程序，仅连接一台已配对且开启共享的手机。运行 `./.tools/sdk10/dotnet.exe run --project tests -- --idle` 后让手机自动锁屏。测试每 30 秒读取一次目录（仅共享相册时读取媒体列表），持续 3 分钟，若连接重建则报错。此测试不写入手机。

真机往返测试需要先退出桌面程序，手机只共享专门的测试目录，确保只有一台已连接手机。执行下列命令后按提示配对。此测试复用当前 Windows 用户的近传配对信息，会在手机共享目录生成以「近传测试-」开头的文件夹，测试后可自行清理。

```powershell
./.tools/sdk10/dotnet.exe run --project tests -- --phone
```

真机相册测试需要 ADB、FFmpeg 和已配对的手机。在工程目录执行下列命令准备样本，手机开启「共享相册」并授权这两项。测试会在手机相册中另存两项 `NearFile-Roundtrip-*` 副本，验证缩略图、视频时长和原文件哈希。测试完成后可删除样本和副本。

```powershell
New-Item -ItemType Directory -Force .tools/albumTest
ffmpeg -f lavfi -i testsrc2=size=640x360:rate=24 -frames:v 1 -q:v 2 .tools/albumTest/NearFile-Test-Grid.jpg
ffmpeg -f lavfi -i testsrc2=size=640x360:rate=24 -t 3 -pix_fmt yuv420p -c:v libx264 .tools/albumTest/NearFile-Test-Clip.mp4
adb shell mkdir -p /sdcard/DCIM/NearFile-Samples
foreach ($file in Get-ChildItem .tools/albumTest -Filter 'NearFile-Test-*') {
    adb push $file.FullName /sdcard/DCIM/NearFile-Samples/
    adb shell am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d "file:///sdcard/DCIM/NearFile-Samples/$($file.Name)"
}
./.tools/sdk10/dotnet.exe run --project tests -- --album
```

源码入口为 `desktop/MainWindow.xaml`、`desktop/Hub.cs` 和 `android/src/app/nearby/Main.java`。网络协议由 `desktop/Wire.cs` 和 `android/src/app/nearby/Link.java` 实现，Android 文档与相册访问分别集中在 `Tree.java` 和 `Gallery.java`。
