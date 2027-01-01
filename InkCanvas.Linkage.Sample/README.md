# InkCanvas.Linkage.Sample

独立 Windows 控制台程序。与 ICC 的唯一通信方式是自定义联动源 v1 命名管道，程序不引用 ICC、Linkage.Core、插件 SDK 或 Agent。整个目录可以单独复制到仓库外构建。

## 启动前

1. 安装 .NET 10 SDK。在本目录打开 PowerShell。
2. 在 ICC 的「设置 → 联动 → 其他联动源」中开启「自定义联动源」。使用同一 Windows 用户和会话运行程序。
3. 选择下面一种模式。ICC 一次只接收一个外部客户端；若内置 PowerPoint 联动已经接管，测试时可暂时关闭它。切换模式前按 `Ctrl+C` 退出当前程序。

## Pptmon

自行取得并按许可使用 Pptmon。以下命令适用于 `0.2.5.2`，从本目录运行，按实际位置调整第一行。已运行默认管道服务时直接执行第二行。

```powershell
& '..\ref\Pptmon-0.2.5.2-SIFWARE.Public\Pptmon.Server.exe' --no-http --no-close-wpp --no-log --engine office,wps
dotnet run -c Release -- pptmon
```

打开演示文稿，控制台显示 `ICC connected` 后即可测试。若服务端使用 `--pipe mypipe`，客户端对应运行 `dotnet run -c Release -- pptmon mypipe`。示例不会启动或关闭外部服务。

- 通过 Pptmon 的 JSON 行协议和 `watch` 事件更新状态，命令结果直接采用响应中的最新状态；仅在空闲等待文稿、开始或结束放映后短暂查询。单次查询或命令超时只返回失败，不主动断开重连。
- 优先选择正在放映的主实例或选中实例；命令携带目标会话 ID。文稿切换后拒绝旧命令。
- 根据实例声明的能力启用开始、结束放映、前后翻页和跳页。放映前、结束屏或页码无效时不猜当前页；以实际查询结果更新 ICC。
- 保存过的文稿使用文件路径作为 `documentId`，因此 ICC 会收到路径。未保存时使用会话 ID，重开后无法保证恢复墨迹。没有可用文稿时释放 ICC 管道。

[Pptmon](https://sfkgr.me/a/pptmon) 由 SIFWARE 和 Dubi906w 提供。本示例不包含其二进制文件，也不代表其官方认可。请遵守发行包的 `EULA.txt`，特别是非商业用途和再分发限制。

## Microsoft PowerPoint / Office.js（实验性）

此模式独立运行，无需 Pptmon。目标为 Windows 桌面版 PowerPoint，加载项需要能访问微软 Office.js CDN。

1. 检查本机开发证书：`dotnet dev-certs https --check --trust`。若缺少受信任的证书，在确认信任本机 ASP.NET Core 开发证书后执行 `dotnet dev-certs https --trust`。程序不会自行修改证书信任。
2. 运行 `dotnet run -c Release -- officejs`。程序仅在本机 `https://localhost:43127` 提供任务窗格和 WSS；控制台打印加载项清单路径和本次运行的配对码。
3. 按[微软的共享文件夹侧载说明](https://learn.microsoft.com/office/dev/add-ins/testing/create-a-network-shared-folder-catalog-for-task-pane-and-content-add-ins)，将 `OfficeJs/AddIn/manifest.xml` 复制到专用共享目录。在 PowerPoint 信任中心的受信任加载项目录中添加该目录的 UNC 地址，勾选「在菜单中显示」，重启 PowerPoint，从「更多加载项 → 共享文件夹」打开示例。无需共享程序目录或证书。
4. 在任务窗格输入配对码，点击「连接」，保持窗格运行并开始放映。服务校验来源和配对码，只接受一个已配对的加载项。连接断开后可重新配对。

**视图和页码限制：** [Office.js](https://learn.microsoft.com/office/dev/add-ins/powerpoint/powerpoint-add-ins) 的 `Read` 同时包含阅读视图和放映视图，两者都会触发联动。编辑视图释放 ICC 管道。加载项支持请求上一页、下一页和跳页，不声明开始和结束放映。总页数需要 PowerPointApi 1.2。

默认关闭按页墨迹同步。仅当确认当前 Office 版本的选中页跟随实际放映页时，才在配对前勾选实验选项；否则可能把墨迹存到错误页。加载项将文稿 URL 的摘要用作文稿标识，URL 变化或未保存文稿重载会导致标识变化。两种模式的 `sourceId` 不同，墨迹分别保存。

## 自检与发布

```powershell
dotnet run -c Release -- --selfcheck
dotnet publish -c Release
```

自检使用临时管道，无需运行 ICC、Pptmon 或 Office，覆盖握手、能力协商、文稿选择、命令校验、状态更新、Pptmon 事件推送、超时不重连和重新连接。发布时保留整个 `bin/Release/net10.0-windows/publish` 目录。默认发布依赖 .NET 10 和 ASP.NET Core 10 运行时；也可使用 `dotnet publish -c Release -r win-x64 --self-contained true` 生成自包含版本。
