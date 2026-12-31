<p align="center">
  <img src="图标.png" width="180" alt="文件传输工程师应用图标">
</p>

# 文件传输工程师

[![.NET](https://img.shields.io/badge/.NET-10-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![.NET MAUI](https://img.shields.io/badge/.NET_MAUI-Android_%7C_iOS_%7C_macOS_%7C_Windows-512BD4)](https://learn.microsoft.com/dotnet/maui/)

FileTransferEngineer（文件传输工程师）是一个基于 .NET MAUI 的本地文件管理与局域网传输工具。它把文件集中保存在应用自己的工作区中，提供文件整理、压缩与解压、常用文档预览、调用系统应用打开以及内嵌 WebDAV 文件共享等能力。

应用在 Android 上还可以作为系统分享目标，将其他应用发送的文件安全保存到“收件箱”。

## 功能特性

### 文件管理

- 以网格视图浏览应用工作区，支持按名称搜索和多选。
- 新建文件夹、重命名、复制、粘贴、移动和删除文件或文件夹。
- 支持多项目批量复制、移动、删除和压缩；移动或复制前会检查同名冲突。
- 支持将文件拖到文件夹上移动；在目标文件夹长按空白区域可粘贴或刷新。
- 显示文件大小、位置、创建时间、修改时间；文件夹会递归统计包含的文件、子文件夹和总大小。
- 左侧固定的“收件箱”目录用于接收外部文件，目录本身受保护，不能移动、重命名或删除。
- 支持跟随系统、浅色和深色三种外观。

### 压缩包

- 可将同一文件夹中的单个或多个项目压缩为 ZIP。
- 可将 ZIP、RAR 和 7Z 压缩包解压到自动创建的新文件夹。
- 解压前检查条目路径，拒绝路径穿越、不安全的条目名和归档内链接；失败或取消时会清理临时目录。
- 暂不支持加密压缩包和分卷压缩包。

### 文件预览

点击文件会进入只读预览页。预览器优先根据文件内容判断类型，再结合扩展名选择显示方式。

| 类型 | 能力 |
| --- | --- |
| 文本与源码 | 显示纯文本、Markdown、JSON、XML、配置文件和常见源码，自动识别 UTF-8、UTF-16 与 GB18030；最多读取前 2 MB。 |
| CSV | 显示为表格，保留带引号的逗号、换行和转义引号；最多读取 5 MB、5,000 行、256 列和 50,000 个单元格。 |
| 图片 | 支持常见的 PNG、JPEG、GIF、BMP 和 WebP，提供缩放与拖动查看。Android 上会按需降低超大图片的解码尺寸并处理 EXIF 旋转。 |
| PDF | Android 应用内渲染，支持翻页、缩放和拖动；其他平台会提示使用外部应用打开。 |
| Office | 支持 DOCX、XLSX 和 PPTX 的基础排版预览，较大的文档会提示内容已截取。Office 预览不是完整排版引擎，复杂版式、字体或对象可能与原应用不同；文件超过 100 MB 时不加载。 |
| ZIP | 在应用内浏览目录和文件；可打开嵌套条目，最多展开两层。加密条目、链接条目和损坏条目不会被执行或跟随。 |

文档、旧版 Office 格式、音频、视频、APK、RAR、7Z 等其他文件会提示通过系统应用打开：

- Android 会列出可处理该类型的已安装应用，也可以打开系统安装器安装 APK。
- Windows 会打开“打开方式”窗口。
- iOS 和 macOS 暂不支持选择其他应用打开，但可以通过系统分享面板发送文件。

### 局域网 WebDAV 共享

- 在“设置 → WebDAV 文件服务”中启动内嵌服务，连接地址会直接显示在页面上。
- 仅绑定已连接的 Wi-Fi 地址，不监听 SIM 移动网络；默认使用 8080 端口，被占用时会依次尝试其他端口并显示实际地址。
- 每次启动生成一个新的 4 位动态密码，用户名为 `filemanager`。停止服务或重新启动后，旧密码失效。
- 标准 WebDAV 客户端可使用 HTTP Basic 认证访问；支持常见的目录列举、上传、下载、新建目录、删除、移动、复制和锁定操作。
- 也可以直接用同一 Wi-Fi 下的电脑浏览器打开地址，在网页中输入动态密码后管理文件。网页端支持上传、下载、新建文件夹、重命名、删除、移动、复制、压缩、解压、查看属性、排序以及网格/列表视图切换。
- 浏览器会话使用 HttpOnly Cookie；WebDAV 客户端和网页端都会拒绝越界路径，并保护固定的“收件箱”目录。

> [!WARNING]
> WebDAV 服务使用明文 HTTP，且动态密码只有 4 位，仅适合在可信的家庭或办公局域网内临时使用。不要在公共 Wi-Fi 上启动服务，也不要把端口映射到公网。

## 平台支持

项目当前定义了以下目标框架：

| 平台 | 最低系统版本 | 目标框架 |
| --- | --- | --- |
| Android | Android 5.0（API 21） | `net10.0-android` |
| iOS | iOS 15 | `net10.0-ios` |
| Mac Catalyst | Mac Catalyst 17（macOS 14） | `net10.0-maccatalyst` |
| Windows | Windows 10 版本 1809（10.0.17763） | `net10.0-windows10.0.19041.0` |

Android 和 Windows 由当前仓库直接提供“用其他应用打开”的实现；应用内 PDF 预览目前仅在 Android 上实现。Android 还额外提供“保存到文件传输工程师”的系统分享入口、后台导入进度通知和 APK 安装器集成。

## 使用说明

### 文件放在哪里

应用只管理自己的私有工作区，不直接浏览设备的全部文件。工作区位置由 `FileSystem.AppDataDirectory` 下的 `FileManager` 目录决定，不同平台会映射到各自的应用数据目录。

可以通过以下方式把文件放入工作区：

1. 启动 WebDAV 服务，从同一局域网中的电脑或支持 WebDAV 的客户端上传。
2. 在 Android 的其他应用中分享文件，选择“保存到文件传输工程师”，文件会保存到“收件箱”。
3. 将工作区内的文件压缩、解压、复制或移动到其他目录。

删除操作不会进入回收站。卸载应用或清除应用数据也会删除工作区中的文件，请先备份重要内容。

### 在 Android 上接收文件

1. 在相册、聊天或文件应用中选择一个或多个文件。
2. 点击“分享”，选择“保存到文件传输工程师”。
3. 导入会在前台服务中完成并显示进度通知；完成后点击通知即可打开“收件箱”。

导入时会先写入临时文件，完整写入后再移动到“收件箱”；不会覆盖已有同名文件，而是自动添加 `(1)`、`(2)` 等后缀。部分 Android 版本首次导入文件时需要授予通知权限。

### 通过浏览器传输文件

1. 确认手机和电脑连接同一个 Wi-Fi。
2. 在应用中打开“设置”，启动 WebDAV 服务。
3. 在电脑浏览器中打开页面显示的地址，输入手机端显示的 4 位动态密码。
4. 在网页中上传、下载或整理文件；使用完毕后回到应用停止服务。

如果需要使用第三方 WebDAV 客户端，请输入页面显示的完整地址、用户名 `filemanager` 和本次启动对应的动态密码。

## 开发

### 环境要求

- .NET 10 SDK
- .NET MAUI 工作负载
- Windows 构建需要 Windows App SDK 与 Windows 10 1809 或更高版本
- Android 构建需要 Android SDK、JDK 和 Android 模拟器或设备
- iOS 与 Mac Catalyst 构建需要 macOS、Xcode 及对应的 MAUI 工作负载

安装完整 MAUI 工作负载：

```powershell
dotnet workload install maui
```

也可以只安装所需平台的工作负载，例如 `maui-windows`、`maui-android`、`maui-ios` 或 `maui-maccatalyst`。

### 还原与构建

```powershell
dotnet restore FileTransferEngineer.slnx

# Windows
dotnet build FileTransferEngineer/FileTransferEngineer.csproj -f net10.0-windows10.0.19041.0

# Android
dotnet build FileTransferEngineer/FileTransferEngineer.csproj -f net10.0-android
```

运行应用：

```powershell
dotnet run --project FileTransferEngineer/FileTransferEngineer.csproj -f net10.0-windows10.0.19041.0
```

也可以使用 Visual Studio 打开 `FileTransferEngineer.slnx`，选择目标平台后直接调试。

Windows 上，[`Directory.Build.props`](Directory.Build.props) 默认把生成物放在 `%SystemDrive%\Users\Public\FileTransferEngineer\artifacts`，以避免 Android 的 AAPT2 无法处理包含中文的源码路径。

### 测试

```powershell
dotnet test FileManager.Service.Tests/FileManager.Service.Tests.csproj
```

服务层测试使用 xUnit，覆盖本地文件操作、批量移动/复制/删除、压缩与解压、预览解析、导入收件箱、WebDAV 协议、浏览器会话和路径安全等核心逻辑。

## 项目结构

| 项目 | 职责 |
| --- | --- |
| `FileTransferEngineer` | MAUI 应用入口、依赖注入、平台清单，以及 Android 收件导入服务。 |
| `FileManager.MAUI` | 页面、视图模型、主题、预览导航、外部应用打开和 WebDAV 服务生命周期管理。 |
| `FileManager.Service` | 与 UI 无关的核心逻辑：本地文件操作、压缩解压、预览内容读取、Office 转换、收件导入和内嵌 WebDAV 服务器。 |
| `FileManager.Service.Tests` | 对服务层进行隔离测试的 xUnit 测试项目。 |

核心文件操作集中在 `FileManager.Service`，MAUI 层只负责交互与平台适配，因此文件系统规则、WebDAV 协议和预览解析可以在不同平台复用并独立测试。

## 安全与边界

- 所有工作区路径都会被规范化并限制在管理根目录内，拒绝绝对路径、`..` 穿越和符号链接等重解析点。
- 复制和上传先写入临时位置，完成后再发布；应用内移动、复制操作不会静默覆盖同名项目。
- 压缩包预览和解压会检查条目路径，不跟随归档内链接，也不执行压缩包中的内容。
- Android 收到的文件名会移除路径和控制字符，并限制过长的 UTF-8 文件名。
- 预览 HTML 会转义文件内容，WebView 会阻止导航到本地预览之外的地址；Android 上还禁用了 JavaScript、文件访问和网络加载。
- WebDAV 服务不提供 HTTPS，不应暴露到不可信网络或公网。

## 第三方组件

项目使用的图标、SharpCompress 和 Open XML SDK 等第三方组件及其许可说明见 [`THIRD_PARTY_NOTICES.md`](THIRD_PARTY_NOTICES.md)。
