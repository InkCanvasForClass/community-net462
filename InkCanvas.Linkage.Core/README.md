# InkCanvas.Linkage.Core

**面向 MVVM 的 Windows 演示文稿联动库。** 库提供 PowerPoint 连接、文稿开关、放映和页码状态，以及放映控制接口。可独立接入其他桌面应用或控制台程序，无需构建或启动 Ink Canvas，也不依赖 WPF 或特定的 MVVM 框架。

## MVVM 接入

- **Core** 负责与 PowerPoint 通信，通过 `IPresentationLinkSource` 提供 `PresentationLinkState` 状态快照、`StateChanged` 事件和放映控制方法。
- **ViewModel** 订阅状态事件，将连接、放映和页码状态公开为可绑定属性，并将翻页等操作封装为命令。状态事件由库内部的 STA 线程派发，更新绑定属性前应切回宿主的 UI 线程。
- **View** 绑定 ViewModel 的属性和命令，无需直接处理 PowerPoint 连接或 COM 对象。

实际接入可参考 Ink Canvas 的 [`PresentationLinkViewModel`](<../Ink%20Canvas/ViewModels/PresentationLinkViewModel.cs>)。

## 独立构建

在 Windows 上安装 .NET SDK（以下命令使用 .NET 10 SDK），确保 NuGet 源可用，然后在仓库根目录运行：

```powershell
# 构建全部目标框架
dotnet build "InkCanvas.Linkage.Core/InkCanvas.Linkage.Core.csproj" -c Release

# 也可以只构建宿主需要的目标
dotnet build "InkCanvas.Linkage.Core/InkCanvas.Linkage.Core.csproj" -c Release -f net48
dotnet build "InkCanvas.Linkage.Core/InkCanvas.Linkage.Core.csproj" -c Release -f net10.0-windows
```

| 适用宿主（Windows） | 目标框架                                                                        |
| ------------------- | ------------------------------------------------------------------------------- |
| .NET Framework      | `net45`、`net462`、`net472`、`net48`                                    |
| .NET                | `net5.0-windows`、`net6.0-windows`、`net8.0-windows`、`net10.0-windows` |

各目标的产物位于 `bin/Release/<目标框架>/`（相对本目录）。`dotnet build` 会还原 NuGet 依赖，并为同级的 [`InkCanvas.PPTAgent.Contracts`](../InkCanvas.PPTAgent.Contracts/) 选择兼容的目标框架。协议库也单独提供 `netstandard2.0` 目标，供只引用协议类型的项目使用。构建这两个库无需安装 Office，也无需构建 VSTO 加载项。两库使用仓库专用的 `build/InkCanvas.snk` 做强名称签名；将源码放进自己的仓库时，请连同密钥一起保留以下目录结构：

```text
build/
  InkCanvas.snk
InkCanvas.Linkage.Core/
  InkCanvas.Linkage.Core.csproj
InkCanvas.PPTAgent.Contracts/
  InkCanvas.PPTAgent.Contracts.csproj
```

还原现代 .NET 目标时可能出现 `NU1701`：`MicrosoftOfficeCore` 使用了 .NET Framework 兼容资产。构建成功后，可用下面的示例验证桌面版 PowerPoint 联动。

## 引用到自己的项目

推荐使用项目引用。SDK 会按宿主框架选择兼容产物，并处理项目和 NuGet 依赖。现代 .NET 宿主请使用 Windows TFM（例如 `net10.0-windows`），避免 SDK 回退到 .NET Framework 产物（`NU1702`）。将下例的 `YourApp/YourApp.csproj` 替换为宿主项目路径：

```powershell
dotnet add "YourApp/YourApp.csproj" reference "InkCanvas.Linkage.Core/InkCanvas.Linkage.Core.csproj"
```

如果手动引用 DLL，请选择与宿主兼容的 Core 产物目录，并一起部署该目录中的 `InkCanvas.Linkage.Core.dll` 和 `InkCanvas.PPTAgent.Contracts.dll`。各目标均依赖 PowerPoint/Office Interop，只有 .NET Framework 目标还依赖 `Newtonsoft.Json`。现代 .NET 目标使用运行时自带的 `System.Text.Json`。

## NuGet 发布版本

两个包分别在 [Core 项目](InkCanvas.Linkage.Core.csproj)和 [Contracts 项目](../InkCanvas.PPTAgent.Contracts/InkCanvas.PPTAgent.Contracts.csproj)的 `<Version>` 中维护版本，独立于主程序的 `version.json`。只给需要发布新版的包升版。Core 对 Contracts 的最低依赖版本自动取自 Contracts 项目；工作流先推 Contracts，再推 Core，已发布的版本会跳过。

## 选择联动模式

| 模式                        | 连接方式及运行条件                                                                                                                                                           |
| --------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `Com`                     | 直接连接当前 Windows 会话中已启动的桌面版 PowerPoint。设置 `PresentationLinkOptions.SupportWps = true` 后，找不到 PowerPoint 时也会尝试连接 WPS 演示。首次接入可用此模式。 |
| `Rot`                     | 通过 Windows 运行对象表（ROT）查找已启动的 PowerPoint，无需加载项。                                                                                                          |
| `Agent`（VSTO，尚未完成） | 通过命名管道接收 PowerPoint 状态并发送命令。需要另行安装并启用 [PPT Agent VSTO 加载项](../InkCanvas.PowerPointAddIn/)，并以相同权限级别运行 PowerPoint 和宿主应用。           |

## 最小运行示例

[`Sample/Program.cs`](Sample/Program.cs) 是一个独立的 .NET 10 控制台示例，直接引用联动库。示例不在主解决方案中。在 Windows 上打开一份 PowerPoint 文稿，然后从仓库根目录选择一种模式运行：

```powershell
dotnet run --project "InkCanvas.Linkage.Core/Sample/InkCanvas.Linkage.Sample.csproj" -- --com
dotnet run --project "InkCanvas.Linkage.Core/Sample/InkCanvas.Linkage.Sample.csproj" -- --rot
dotnet run --project "InkCanvas.Linkage.Core/Sample/InkCanvas.Linkage.Sample.csproj" -- --vsto
```

省略参数时使用 `--com`。`--vsto` 使用 `Agent` 后端，功能尚未完成，示例启动时会提示。

在 PowerPoint 中开始放映、翻页，再按 Esc 退出放映。控制台会输出连接、放映和页码状态；`CurrentSlide` 从 1 开始，`0` 表示页码未知。回到控制台按 Enter 退出示例。

### 常用 API

- `StartMonitoring()` 启动监控；通过 `State` 读取最新状态，或订阅 `StateChanged` 和 `PPTConnectionChanged` 获取变化。需要分别处理文稿或放映事件时，可订阅 `PresentationOpen`、`PresentationClose`、`SlideShowBegin`、`SlideShowNextSlide` 和 `SlideShowEnd`。
- `TryStartSlideShow()`、`TryEndSlideShow()`、`TryNavigateNext()`、`TryNavigatePrevious()` 和 `TryNavigateToSlide(n)` 用于控制放映。跳转页码从 1 开始；检查方法返回值，通过状态事件确认实际变化。
- `StopMonitoring()` 暂停监控，之后可再次调用 `StartMonitoring()`；退出时用 `Dispose()` 或 `using` 释放联动源。

如果没有收到连接事件，先确认桌面版 PowerPoint 已启动，且与宿主在同一 Windows 会话、同一权限级别运行。使用 `Agent` 时，再到 PowerPoint 的 COM 加载项列表确认加载项已启用。可通过 `PresentationLinkOptions.Log` 查看连接日志。
