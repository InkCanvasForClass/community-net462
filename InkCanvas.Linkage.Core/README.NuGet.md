# InkCanvas.Linkage.Core

用于 Windows 桌面应用的演示文稿联动库。可监听 PowerPoint 的连接、文稿、放映和页码变化，并控制放映和翻页。无需运行 Ink Canvas，也不依赖 WPF。

## 安装

```powershell
dotnet add package InkCanvas.Linkage.Core
```

包内目标框架：`net45`、`net462`、`net472`、`net48`、`net5.0-windows`、`net6.0-windows`、`net8.0-windows`、`net10.0-windows`。现代 .NET 项目请使用 Windows 目标框架。NuGet 会自动还原 `InkCanvas.PPTAgent.Contracts`。

## 快速开始

在同一 Windows 会话中打开桌面版 PowerPoint 和一份文稿，用相同权限级别运行宿主程序：

```csharp
using System;
using InkCanvasLinkage.Core;

class Program
{
    static void Main()
    {
        using (var source = PresentationLinkSourceFactory.Create(PresentationLinkMode.Com))
        {
            source.StateChanged += state => Console.WriteLine($"{state.CurrentSlide}/{state.TotalSlides}");
            source.StartMonitoring();
            Console.ReadLine();
        }
    }
}
```

开始放映并翻页，控制台会输出页码；`0` 表示当前页未知。UI 应用在 `StateChanged` 回调中更新界面前，请切回 UI 线程。若要在找不到 PowerPoint 时尝试连接 WPS 演示，可给工厂方法传入 `new PresentationLinkOptions { SupportWps = true }`。

[联动模式、放映控制 API 和完整示例](https://github.com/InkCanvasForClass/community-net462/tree/17194-ep/InkCanvas.Linkage.Core)
