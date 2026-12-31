# RdpDesktop · 远程桌面

一个基于 [Avalonia](https://avaloniaui.net/) 与 .NET 10 的 Windows 远程桌面（RDP）客户端。它把系统自带的 `mstscax.dll`（远程桌面 ActiveX 控件）放进**独立子进程**中承载，再嵌入主界面显示——单个远程会话崩溃不会拖垮主程序，主界面会重建会话并自动重连。

## 功能特性

- **连接管理**：保存多条连接记录，支持新增、编辑、删除、搜索；每条记录包含图标（emoji）、名称、主机、端口（默认 3389）、用户名、密码、备注。
- **列表排序**：右键「上移 / 下移」，或在列表中直接拖动换位。
- **多会话**：以标签页打开多个远程桌面；支持**平铺**同时显示所有会话，以及**全屏**显示当前会话。
- **自动重连**：非用户主动断开（网络中断、子进程崩溃）时，自动以全新会话重连；连续 5 次未登录成功则停在「已断开」，等待手动重连。
- **进程级隔离**：每个会话由独立的宿主进程承载 RDP 控件，控件内部崩溃只影响该会话子进程，主界面无感。
- **按需输入密码**：连接记录里密码留空时，点击连接会弹窗要求输入，可勾选是否保存密码。
- **诊断日志**：自动记录启动、异常、原生崩溃转储与关键事件，方便定位闪退问题。

## 环境要求

- Windows 10 / 11（x64），依赖系统自带的远程桌面控件 `mstscax.dll`
- [.NET 10 SDK](https://dotnet.microsoft.com/download)（构建需要；运行是否需要取决于发布方式）

> 本项目仅支持 Windows，无法在 macOS / Linux 上运行。

## 构建与运行

```bash
# 还原依赖并直接运行（调试）
dotnet run --project RdpDesktop.csproj

# 构建 Release
dotnet build RdpDesktop.csproj -c Release

# 发布
dotnet publish RdpDesktop.csproj -c Release -r win-x64
```

在 Visual Studio 中打开 `RdpDesktop.slnx` 后，也可以直接使用内置的 `FolderProfile` 发布配置。

发布前如需更新版本号，请同步修改 `RdpDesktop.csproj` 中的 `<Version>`（标题栏会自动读取并展示）。

## 使用方法

### 1. 添加连接

启动后，在左侧栏点击 **「新增」**（或按 `Ctrl+N`），填写：

| 字段 | 说明 |
| --- | --- |
| 图标 | 列表中显示的 emoji，默认 🖥️ |
| 名称 | 连接显示名，例如「开发服务器」 |
| 主机 | IP 或域名，例如 `192.168.1.10` |
| 端口 | 默认 `3389` |
| 用户名 | 远程桌面登录用户名 |
| 密码 | 可留空，连接时会弹窗询问 |
| 备注 | 任意备注信息，参与搜索匹配 |

### 2. 发起连接

选中一条连接后，**双击**、按 `Enter`，或点击 **「连接」**。同一个连接已经打开时会直接切换到已有标签页，不会重复打开。

若该连接未保存密码，会弹出密码输入框，可勾选「保存密码」将密码写回该条连接。

### 3. 管理会话

- **标签页切换**：点击顶部标签切换当前会话。
- **平铺**：点击标签栏右侧的「平铺」开关，所有会话同时平铺显示。
- **全屏**：点击「全屏」按钮进入当前会话全屏显示，按 `F11` 或点击右上角「退出全屏」返回。
- **Ctrl+Alt+Del**：点击标签栏右侧按钮，向远程桌面发送 `Ctrl+Alt+Del`。
- **关闭标签**：点击标签上的 `✕`；右键标签可选择「关闭」或「关闭其他」。

### 4. 搜索与整理

- 搜索框支持按**名称、主机、用户名、备注**进行模糊匹配（不区分大小写），`Ctrl+F` 可快速聚焦搜索框。
- 在列表中右键可执行「连接 / 编辑… / 上移 / 下移 / 删除」；也可以按住列表项上下拖动调整顺序。
- 点击左侧栏与内容区之间的 `‹ / ›` 把手可折叠或展开连接列表。

### 快捷键

| 快捷键 | 作用 |
| --- | --- |
| `Ctrl+N` | 新增连接 |
| `Ctrl+F` | 聚焦搜索框 |
| `Enter` | 连接选中的记录 |
| `Delete` | 删除选中的记录（带确认） |
| `F11` | 进入 / 退出全屏（全局热键，焦点在远程画面内同样有效） |

> 除 `F11` 外，以上快捷键仅在焦点位于主窗口（列表、搜索框等）时生效；焦点进入远程画面后，按键会直接发送给远程桌面。

## 数据与日志

| 内容 | 位置 |
| --- | --- |
| 连接配置 | `%APPDATA%\RdpDesktop\connections.json` |
| 运行日志 | `%LOCALAPPDATA%\RdpDesktop\Logs\app.log`（历史日志轮转为 `app.old.log`） |
| 崩溃转储 | `%LOCALAPPDATA%\RdpDesktop\Logs\crash_yyyyMMdd_HHmmss.dmp` |

注意事项：

- 连接配置以 JSON **明文**保存（包含密码字段），请勿将配置文件随意分享或提交到版本库。
- 配置文件损坏时会自动备份为 `connections.json.bad` 并以空列表启动，避免程序无法打开。
- 旧版本存放在程序目录下的 `connections.json` 会在首次启动时自动迁移到用户目录。

## 项目结构

```
RdpDesktop/
├── Program.cs                 # 入口：初始化日志 / OLE，分发 --session-host 会话宿主模式
├── App.axaml(.cs)             # Avalonia 应用与全局样式
├── RdpDesktop.csproj          # 项目文件（net10.0-windows）
├── app.manifest               # DPI 感知（PerMonitorV2）与系统兼容性声明
├── Assets/app.ico             # 应用图标
├── lib/
│   └── Interop.MSTSCLib.dll   # 由 mstscax.dll 生成的 COM 类型库互操作程序集
├── Models/
│   └── ConnectionProfile.cs   # 连接记录模型
├── Services/
│   ├── ConnectionStore.cs     # 连接配置 JSON 读写、迁移与容错
│   ├── SessionProcess.cs      # 会话子进程客户端（启动、收发行协议、崩溃上报）
│   └── CrashLogger.cs         # 崩溃日志、minidump 与日志轮转
├── Interop/
│   ├── ComInterfaces.cs       # COM 接口定义
│   ├── NativeMethods.cs       # Win32 P/Invoke 声明
│   ├── RdpComSession.cs       # 封装 mstscax 控件（连接、事件、命令）
│   ├── RdpEventSink.cs        # COM 事件接收器
│   └── SessionHost.cs         # 会话宿主（--session-host）：创建画布窗口并承载控件
├── Controls/
│   ├── RdpComHost.cs          # 将子进程画布嵌入 Avalonia 的宿主控件
│   ├── SessionLayoutPanel.cs  # 标签 / 平铺布局面板
│   └── RdpSessionView.axaml   # 单个会话视图
├── ViewModels/
│   ├── MainViewModel.cs       # 主窗口逻辑：连接列表、排序、会话与自动重连
│   └── SessionViewModel.cs    # 单个会话的状态与事件转发
└── Views/
    ├── MainWindow.axaml(.cs)          # 主窗口：标题栏、侧栏、标签栏、会话区、快捷键
    ├── ConnectionEditorWindow.axaml(.cs) # 新增 / 编辑连接对话框
    ├── CredentialsWindow.axaml(.cs)   # 临时输入密码对话框
    └── ConfirmWindow.axaml(.cs)       # 确认对话框
```

## 架构简述

```
主进程（Avalonia UI）
  MainWindow → MainViewModel → SessionViewModel → SessionProcess
        │                                              │ 启动 `RdpDesktop.exe --session-host`
        │                                              ▼
        │                                    子进程 SessionHost
        │                                    ├─ 创建画布窗口（STATIC）
        │                                    ├─ OLE 激活 mstscax 控件
        │                                    └─ 通过 stdio JSON 行协议与主进程通信
        └─ 宿主控件 SetParent 子进程画布窗口到 Avalonia 容器中显示
```

- **启动协议**：主进程把连接配置 JSON 作为子进程 `stdin` 的第一行写入；子进程准备就绪后通过 `stdout` 返回 `ready` 及画布窗口句柄。
- **事件（子进程 → 主进程）**：`ready`、`connecting`、`connected`、`disconnected`、`fatal`、`logonerror`、`logincompleted`、`initfailed`。
- **命令（主进程 → 子进程）**：`connect`、`disconnect`、`cad`（Ctrl+Alt+Del）、`focus`、`dispose`。
- **自动重连**：`SessionProcess` 检测到子进程意外退出或会话断开（且非用户主动断开）时，`MainViewModel` 会销毁旧会话并用同一配置重建全新子进程，最多连续尝试 5 次。

## 常见问题

**为什么每个会话要单独开一个子进程？**
`mstscax` 控件在内部异常时会导致进程直接崩溃，并且复用刚断开的控件重新连接也可能触发崩溃。将控件隔离到子进程后，崩溃只影响该会话，主程序可以无感地重建会话。

**连接失败怎么排查？**
查看日志 `%LOCALAPPDATA%\RdpDesktop\Logs\app.log`，里面记录了连接各阶段事件与错误码；若发生原生崩溃，同目录下还会生成 `crash_*.dmp` 转储文件。
