# SuperTerm for macOS

标准版最低目标系统为 macOS 15。macOS 12 Monterey、13 Ventura 和 14 Sonoma 使用 0.1.19 Monterey 兼容包。Apple Silicon 选 arm64，Intel 选 x64。请在 Mac 上解压对应的 ZIP，打开解压目录里的 `SuperTerm.app`。

Intel Monterey 使用 `SuperTermMac-0.1.19-monterey-x64.zip`。如果 Finder 提示「无法打开」并显示 `-47`，先用 ⌘Q 退出仍在运行的 SuperTerm，将 ZIP 保存到 Mac 本机的「下载」目录，解压后打开新目录里的 `SuperTerm.app`。

应用自带运行时，采用临时签名。macOS 12 首次打开从 Safari 下载的预览版时，如果提示 Apple 无法检查软件，请在 Finder 按住 Control 点击 `SuperTerm.app`，从菜单选择「打开」，再在弹窗中点击「打开」。也可以在尝试启动后一小时内到「系统偏好设置 → 安全性与隐私 → 通用」点击「仍要打开」。系统会记住对该应用的放行。

如果仍无法启动，可把 `SuperTerm.app` 拖到终端中确定它的路径，再用 `codesign --verify --deep --strict --verbose=2` 加上该路径检查签名。

发布附件和两种安装方式见 [GitHub 发布说明](https://github.com/YJQ-YYDS/SuperTerm/releases/tag/v1.4.66)。

## 当前功能

- 主窗口按 Windows 版排列快速命令、Console、管理员终端、会话管理、工作区工具栏和底部快捷命令。保留 macOS 系统菜单、窗口按钮和明暗外观。
- 会话设置提供 SSH、Serial、Telnet、SFTP、FTP、SCP 和 RDP。可选密码、私钥和键盘交互认证，支持密码重试、确认主机指纹、SSH 断线重连和绑定 MFA。密码、私钥与 MFA 数据以系统钥匙串保护的密钥加密。
- 会话树支持目录配色和子级连线、搜索、拖拽、多选删除、导入预览和重复处理。导出可勾选目录及会话并用搜索定位，已勾选的内容会保留。SuperTerm 会话 ZIP、快捷命令 JSON 两个平台可双向交换。带凭据的 ZIP 需输入导出口令，目标电脑重新保护凭据。串口需选择目标电脑的设备，MFA 账号另用加密备份迁移并重新绑定。
- 快捷命令管理左侧显示多级目录树，右侧显示命令列表。支持搜索、拖入和拖出目录、排序、勾选批量删除和导出、批量执行、密码项、多条命令和终端流程。编辑窗口自动列出变量并提供带行号的命令预览。底栏默认每行 8 条，可滚动查看两行之外的命令。
- 每组标签显示全局编号与连接状态。「＋」和标签选择器固定在右侧，过多标签可以横向滚动。支持左右、上下或网格分屏，拖动标签可排序或合并。SSH 正常退出后，原标签回到本地 Shell。终端工具栏可折叠并重新打开。
- Mac 版 RDP 会话使用 SuperTerm 内置窗口。首次信任时可勾选记住证书，同一地址、端口和指纹再次连接时自动信任。内置窗口支持窗口大小、等比或指定倍率缩放、固定或自适应分辨率以及本机显示帧率上限。服务器提供网络测量时显示平均延迟和带宽。剪贴板通道可用时，`⌘C`、`⌘X` 和 `⌘V` 在远端和 Mac 之间传输纯文本。
- 双栏文件传输在主窗口的独立标签打开，支持 SFTP、SCP 和 FTP。列表支持筛选和排序，双栏支持文件及目录上传与下载、文件属性和队列进度。可拖入 Finder 的文件，也可编辑远端 UTF-8 文本。已连接 SSH 可复用传输通道。普通 SSH 跳转可经首台服务器转发至目标，JumpServer 使用已连接的资产授权。SSH 终端可拖拽上传，兼容 ZMODEM。
- MFA 面板支持验证码刷新、一键复制、图片和屏幕二维码、加密备份，以及 Google 验证器迁移二维码。

更新预览包后，如果「屏幕录制」里已有 SuperTerm 却仍提示申请权限，可以先退出 SuperTerm，再删除旧授权条目，打开新版并再次框选扫码。按系统提示授权后，若 macOS 提示退出应用，请退出并重新打开。使用同一 Developer ID 和 bundle ID 签名的正式版本可维持跨版本的签名身份。
- 录制支持所选终端、整个应用窗口和框选区域。取消选择存放目录后，可点击保存按钮重试。关闭窗口时可保存、放弃或返回录制。TXT 可以按标签分别导出。终端外观支持自定义十六进制颜色和实时预览。
- 使用 ⌘T 新建终端、⌘W 关闭标签、⌘1–9 切换标签、⌘0 搜索标签、⌘F 查找输出、⌘L 聚焦快速命令。终端里用 ⌘C 和 ⌘V 操作剪贴板，Control 组合键发送到 Shell。应用内完整说明可从「设置 → 使用说明」查看。
- 使用红色窗口按钮关闭当前窗口，应用保留在 Dock。点击 Dock 图标可重新开窗，使用 ⌘N 新建窗口、⌘Q 退出应用。

## 使用和构建

应用数据目录为 `~/Library/Application Support/SuperTerm`。`WindowsSource` 保留 Windows 1.4.53 的源码快照，macOS 工程引用其中与格式和终端解析相关的代码。

构建需要 .NET 10 SDK、Go 1.23 或更新版本、PowerShell 7.4 或更新版本和包含两个 macOS 编译目标的 Rust 工具链。在 Mac 上运行 `pwsh -File ./build-macos.ps1`，自包含包会生成到 `dist`。Windows 交叉构建通过 `-RdpTargetDirectory` 提供 Cargo 的目标目录，并使用 `rcodesign` 为应用临时签名。macOS 使用系统的 `codesign` 签名并验证。公开分发需要 Developer ID 签名和 Apple 公证。

构建 Monterey 兼容包可运行 `pwsh -File ./build-macos.ps1 -Monterey -Go /path/to/go1.26/bin/go`。该包自带 .NET 8，PTY 助手使用支持 Monterey 的 Go 工具链构建。Microsoft 已停止对 Monterey 的 .NET 支持，兼容包供旧系统测试，仍需在 macOS 12 上验证启动和连接。

加上 `-Zip` 可生成 ZIP，解压时应用位于以版本和架构命名的独立目录。

### 在 Mac 上自动构建

把 `Build-SuperTerm.command` 和 `SuperTermMac-source.zip` 放在同一目录，也可以把脚本和解压出的 `SuperTermMac-source` 文件夹放在一起。若保存在「下载」目录，可在 macOS 的「终端」里运行以下命令。

```sh
/bin/bash "$HOME/Downloads/Build-SuperTerm.command"
```

首次运行需要联网。脚本按当前 Mac 的芯片和系统版本选择工具链，编译 SuperTerm 和终端助手，复用源码包中同架构的远程桌面组件，再用系统工具临时签名并验证。安装的默认路径为 `~/Applications/SuperTerm.app`。此前只有一个由旧脚本生成的 `SuperTerm Local.*` 副本时，会在原位置更新。下一次用新版脚本和源码 ZIP 重新构建即可自动更新。脚本会等待旧应用退出，在新构建校验完成后安装并在 Finder 中定位应用。用户数据存放在独立的目录。

要重新生成本机构建文件，在 `src` 中运行 `pwsh -File ./packaging/package-local-build.ps1`。脚本从发布目录中对应版本的两个 Monterey 应用包取得远程桌面组件。修改远程桌面源码后，应先用 `build-macos.ps1` 从源码构建并更新这两个应用包。

## 正式分发

发布端使用配有 Apple 开发工具的 Mac，并在钥匙串中保存 Developer ID Application 证书和公证凭据。解压已构建的 `SuperTerm.app` 后，运行下列命令。用自己的签名身份和 `notarytool store-credentials` 保存的配置名称替换示例中的值。

```sh
pwsh -File ./release-macos.ps1 -App ./SuperTerm.app \
  -DeveloperId 'Developer ID Application: Your Name (TEAMID)' \
  -NotaryProfile SuperTerm -Output ./SuperTerm-monterey-x64.zip
```

脚本验证签名、提交 Apple 公证、附加票据并通过 Gatekeeper 评估后才生成 ZIP。接收方解压 ZIP 后双击 `SuperTerm.app`，首次从浏览器下载仍可能看到系统的普通打开确认。 [Apple 公证发布说明](https://developer.apple.com/documentation/security/notarizing-macos-software-before-distribution)

## 功能对齐与验收

| 功能 | 已验证 | 待完成或待实机验收 |
| --- | --- | --- |
| 会话、导入导出 | 双向验证会话 ZIP、加密凭据、串口记录和快捷命令 JSON。离屏验证目录多选、部分勾选、全选、清空和搜索保留勾选 | macOS 文件选取对话框、实机保存及访问钥匙串 |
| SSH、MFA | 模拟服务通过密码重试、主机指纹、键盘交互、加密私钥、MFA 自动填写。二维码解码覆盖 RGBA、RGB PNG 和 JPG | macOS 真实服务器、框选扫码的系统权限和窗口行为 |
| 终端与快捷命令 | 离屏测试覆盖标签溢出、编号和状态、工具栏折叠、分屏、设置保存、会话树和命令目录拖拽、SSH 退出恢复本地 | macOS 实机的鼠标菜单、弹层、拖拽和当前本地 Shell 识别 |
| 文件传输 | Windows 宿主上的 .NET 8 回归覆盖已连接 SSH 打开传输标签、目录列表、上传下载、经首台服务器转发 SFTP 和原终端保留 | macOS 12.3.1 的主线程中止仍缺少具体托管异常。相关诊断记录在程序数据目录的 `diagnostics.log`。真实 JumpServer、ZMODEM 和 Finder 剪贴板互通也需在 Mac 上复测 |
| 远程桌面 | 本机 RDP 验证 TLS、证书确认、640 × 480 图像解码及双向 Unicode 文本剪贴板。离屏验证了证书记忆、证书变化提醒、显示窗口、连接信息和断开 | macOS 实际连接、动态分辨率、键鼠输入和剪贴板。远程编码帧率和码率由 RDP 服务端协商，Mac 界面提供本机显示帧率上限 |
| 录制和导出 | 设置保存、终端编号和多标签工作区通过离屏回归 | macOS 图形录制、保存对话框和播放兼容性 |
| 设备和系统 | 完成 macOS 应用打包与文件完整性核验 | 串口硬件、Retina、输入法、登录自启和系统设置交互需由 Mac 虚拟机或实机验收 |

Windows 的 CMD、WSL、COM 端口、开始菜单和 Windows 远程桌面由 Windows 提供。Mac 版使用本机 Shell、`/dev/cu.*`、Finder、Dock 和内置 RDP。「登录 macOS 时打开 SuperTerm」在下次用户登录时启动当前安装位置的应用。内置 RDP 的剪贴板目前支持纯文本。连接面板显示服务器提供的 RDP 往返延迟和带宽，以及启用信息面板时的最近 20 次 ICMP 探测结果。

