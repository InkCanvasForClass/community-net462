# InkCanvas.PPTAgent.Contracts

InkCanvas PowerPoint 加载项与联动库之间的命名管道协议。命名空间为 `InkCanvasPPTAgent.Contracts`，提供 `PPTPipeMessage<T>` 消息封装、`PPTCommands` 命令、`PPTEvents` 事件以及请求、响应和状态类型。

## 安装

仅需在自己的项目中使用协议类型时：

```powershell
dotnet add package InkCanvas.PPTAgent.Contracts
```

包内目标框架：`net45`、`netstandard2.0`、`net5.0`。引用协议类型无需安装 Office；包内不含加载项，也不负责建立管道连接。

要监控或控制放映，请安装 [InkCanvas.Linkage.Core](https://www.nuget.org/packages/InkCanvas.Linkage.Core)，它会自动拉取此依赖。
