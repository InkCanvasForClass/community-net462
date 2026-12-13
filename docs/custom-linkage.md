# 自定义演示联动源接入

外部演示程序可以绕过 ICC 插件系统、PPT Agent/VSTO 和 COM/ROT，直接通过本机命名管道接入 ICC 的放映联动。第三方只需要实现本协议，不需要引用 ICC 或 Agent 程序集。

示例：`samples/CustomLinkage.Sample`。

## 连接

1. 在 ICC 的「设置 → 联动 → 其他联动源」开启「自定义联动源」。ICC 开始监听，PowerPoint 联动可同时开启。
2. 在同一页面复制接入地址并查看连接状态。固定管道名为 `InkCanvas.CustomLinkage.v1.<Windows 会话 ID>`，例如 `InkCanvas.CustomLinkage.v1.1`，不可修改。
3. 外部程序作为客户端主动连接，先发 `hello`，收到 `helloAck` 后再发首条完整 `state`。
4. 自定义管道一次接入一个客户端。PowerPoint 与自定义源都启用时，先建立有效连接的一方负责联动。另一方可保持连接并待命；当前来源断开或关闭后，待命来源自动接手。外部程序断线后可以重新连接。

管道权限限制为当前登录用户。单帧上限 64 KiB；握手从连接到首条有效 `state` 最多 5 秒，期间 ICC 仍显示等待连接。命令写入和等待回复共用 2 秒时限。

## 分帧

每条消息 = 4 字节小端有符号长度 + 该长度的 UTF-8 JSON。示例中的一行是一条消息，换行不属于分帧。

```text
[length: int32 LE][json body: UTF-8]
```

## 消息

### hello / helloAck

```json
{"type":"hello","version":1,"sourceId":"example.viewer","capabilities":["currentPage","next","previous","goTo"]}
{"type":"helloAck","version":1,"capabilities":["currentPage","next","previous","goTo"]}
```

- `sourceId` 由来源稳定分配，跨重启不变，建议反向域名。
- `capabilities` 只声明本次连接支持的能力。未知名称会被忽略。
- 版本不支持时 ICC 返回 `{"type":"error","error":"..."}` 并关闭连接。

### state

完整快照，不是增量。`isPresenting` 必填；有文稿时提供稳定的 `documentId`，`documentName` 仅用于显示。没有文稿时 `documentId: null` 且 `isPresenting: false`。

```json
{"type":"state","documentId":"deck-123","documentName":"课程演示","isPresenting":true,"currentPage":7}
```

- `currentPage` 从 1 开始。未声明该能力时省略。
- `totalPages` 未声明或暂时未知时省略或写 `null`；不要用 `0` 表示未知。
- 已声明但暂时未知的字段写 `null`。非法快照不会覆盖最后一条有效状态。
- 切换文稿、结束放映、关闭文稿都发送新的完整快照。

### command / result

ICC 只发送双方都声明过的命令。`requestId` 唯一；来源发现文稿已变化时应拒绝执行。

```json
{"type":"command","requestId":"c1","documentId":"deck-123","command":"goTo","page":9}
{"type":"result","requestId":"c1","ok":true}
{"type":"state","documentId":"deck-123","documentName":"课程演示","isPresenting":true,"currentPage":9}
```

命令名：`next`、`previous`、`goTo`、`startShow`、`endShow`。只有 `goTo` 带 `page`。失败返回 `ok: false` 和 `error`（如 `outOfRange`、`documentChanged`、`notAvailable`）。成功后实际状态仍以随后的 `state` 为准。

## 能力与降级

自定义源接手并进入放映后，沿用「设置 → 联动 → 联动控件」的翻页按钮及显示位置。启用页码按钮并允许点击时，声明 `goTo` 的来源可点击页码输入目标页，即使总页数未知。

| 能力                        | 声明后                                    | 未声明或值未知                                                 |
| --------------------------- | ----------------------------------------- | -------------------------------------------------------------- |
| `currentPage`             | 显示页码、按页保存/恢复墨迹、记忆上次位置 | 仍可显示放映状态和普通批注；不猜页码，不把未定位的墨迹写入页码 |
| `totalPages`              | 显示「7 / 30」，已知时校验跳页上界        | 只显示「7」；分页控件隐藏，翻页和按页墨迹仍可用                |
| `previous` / `next`     | 分别启用上一页、下一页                    | 对应按钮、长按、手势、快捷键和快捷面板入口都不发该命令         |
| `goTo`                    | 可跳正整数页；总页数已知时先校验上界      | 不跳页，也不自动跳首页或恢复上次位置                           |
| `startShow` / `endShow` | 按当前状态启用开始/结束放映               | 只跟随外部来源的放映状态，对应按钮不可执行                     |

能力可以单独组合：只声明 `next` 也能翻下一页；只报告 `currentPage` 但不声明 `next/previous` 时，外部翻页仍会驱动 ICC 的按页墨迹切换；只声明 `currentPage`、刻意不声明 `totalPages` 的常见场景完全可用。

## 墨迹目录

自定义源的文稿标识区分 `sourceId` 和 `documentId` 两个字段。ICC 用该标识的 SHA‑256 创建目录；显示名称和总页数变化不会更换目录。旧版自定义联动的 8 位哈希目录仍保留在磁盘上。旧目录没有可确认归属的文稿标识，ICC 不会自动关联它们。

逐页墨迹和 ZIP 使用实际页码，无需为中间空页占用内存。UInk 导出需要连续页索引，演示文稿最多导出 1000 页；未知当前页时，当前画布导出为屏幕批注。小白板仍最多同步前 99 页。

## 运行示例

服务端回归自检（Windows）：`dotnet run --project tests/InkCanvas.Linkage.SelfTests -c Release`。

```powershell
dotnet run --project samples/CustomLinkage.Sample -- --selfcheck
dotnet run --project samples/CustomLinkage.Sample
```

默认只声明 `currentPage`、`next`、`previous`、`goTo`，**不声明 `totalPages`**。连接成功后示例立即进入放映状态，ICC 应出现侧栏翻页控件；按 `e` 可结束放映。快速面板和时间胶囊还取决于 ICC 的「PPT 放映时显示快速面板」「PPT 时间胶囊」设置。其他模式：

```powershell
# 声明已知总页数
dotnet run --project samples/CustomLinkage.Sample -- --total

# 不提供当前页
dotnet run --project samples/CustomLinkage.Sample -- --no-page

# 只报告状态，不响应命令
dotnet run --project samples/CustomLinkage.Sample -- --readonly
```

交互键：`n`/`p` 翻页，`g` 跳页，`s`/`e` 开始/结束放映，`t` 切换放映，`d` 切换文稿，`x` 断开，`q` 退出。每次操作后会回显当前状态，ICC 发来的翻页命令也会回显。
