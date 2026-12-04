# Jory.Communication 架构评审与通用化改造方案

> 评审日期：2026-12-04
> 评审范围：全部 23 个源文件（约 6400 行），目标框架 .NET Framework 4.5.2 / C# 7.3
> 参照开源项目：DotNetty、SuperSocket 2.x、TouchSocket、NetCoreServer、System.IO.Pipelines (Kestrel)、Polly

---

## 1. 现状概览

当前是清晰的三层结构：

```
┌─────────────────────────────────────────────────────────┐
│ Comm 门面层（统一契约）                                    │
│   CommBase：状态机 + 事件 + 发送串行化                     │
│   TcpClientComm / TcpServerComm / TcpSessionComm         │
│   UdpComm / SerialComm / HttpComm                        │
│   TcpReconnectManager（重连策略）                         │
├─────────────────────────────────────────────────────────┤
│ Sockets / Serial 内核层（SAEA 异步 IO）                    │
│   TcpConnector → TcpClientConnection → TcpSession        │
│   TcpServer（Accept 循环 + 会话表）                       │
│   UdpEndpoint（收发串行 + 积压上限 + 失败熔断）             │
│   SerialPortTransport                                    │
├─────────────────────────────────────────────────────────┤
│ Buffers / Core 基础设施                                   │
│   SegmentBufferPool（分段块池）                           │
│   SocketAsyncEventArgsPool（SAEA 对象池 + UserToken 分发） │
│   IPacketReader / DelimiterPacketReader（分帧）           │
└─────────────────────────────────────────────────────────┘
```

**总体结论：架构方向是合理的，分层与职责划分明显优于多数同类自研库，内核层的异步模式写得相当规范；但"统一门面"存在抽象泄漏，重连逻辑三处重复，byte[] 全拷贝 API 与 net452 目标框架是成为通用库的最大障碍。** 不需要推倒重来，需要的是"收缩抽象 + 补齐基础设施 + 现代化工程"。

---

## 2. 做得好的地方（对照开源项目）

| 设计点 | 本项目实现 | 对应开源思想 |
|---|---|---|
| IO 与分帧解耦 | `IPacketReader` 独立接口，会话不关心协议 | DotNetty 的 `ByteToMessageDecoder`、SuperSocket 的 Filter |
| 连接与重连解耦 | `TcpConnector`（单次连接）/ `TcpReconnectManager`（策略）分离 | Polly 的"执行与策略分离"、TouchSocket 的重连插件 |
| SAEA 对象池 + 缓冲池 | `SocketAsyncEventArgsPool` 用 UserToken 分发完成事件，避免反复订阅；`SegmentBufferPool` 大块分段、引用比较字典、租还校验 | 经典 MSDN SAEA 高性能模式，SuperSocket / NetCoreServer 同款思路 |
| 单在途收发循环 | `TcpSession` / `UdpEndpoint` 同一时刻只有一个在途 Receive/Send，同步完成就地循环、异步挂起由回调续接 | 正确的 SAEA 用法，避免了回调重入与乱序 |
| 所有权文档化 | 每个构造参数注明"所有权转移/调用方持有"，池、分包器、会话的释放责任明确 | 通用库最稀缺的品质，很多开源库都没写清楚 |
| 防御性事件分发 | 订阅者异常转投 Error 事件，不炸 IO 循环；无订阅者降级 Trace | DotNetty 的 `FireExceptionCaught` 沿管道传播 |
| UDP 工程细节 | 发送积压上限、连续接收失败熔断（16 次）、残留回调识别（ReceiveOwner）、截断上报 | 多数自研 UDP 封装缺失这些护栏 |
| 异步规范 | 全库 `ConfigureAwait(false)`、`Interlocked`/`Volatile` 使用正确、生命周期令牌与动作令牌严格区分 | 符合 .NET 库代码最佳实践 |

这些是资产，改造时应保留。

---

## 3. 问题清单（按优先级）

### P0 —— 抽象泄漏：`CommBase` 统一契约名不副实

这是架构上最核心的问题。三个子类违背了基类承诺的语义（里氏替换原则）：

1. **`TcpServerComm.SendCoreAsync` 永远抛 `NotSupportedException`**（Comm/TcpServerComm.cs:126）。
   服务端没有"单一对端"，硬塞进点对点契约只能靠抛异常兜底。
2. **`HttpComm.SendCoreAsync` 实际是完整请求-响应**（Comm/HttpComm.cs:89）：等待响应、校验状态码、把响应体经 `DataReceived` 抛回。
   这与基类文档"SendAsync 完成 = 已受理（入队）"直接矛盾；且 `CommBase._sendLock` 把 HTTP 并发串行化，吞吐损失严重；请求与响应靠事件配对，无法关联（并发时根本对不上）。
3. **UDP 的 `Open` 语义不同**（已绑定 ≠ 对端可达）。这一条有文档补救，尚可接受，但说明"连接"这个词本身就统不住三种传输。

对照开源：DotNetty 从不把 HTTP 客户端和 TCP Channel 塞进同一个发送契约；SuperSocket 的 Listener 与 Session 是两套接口；TouchSocket 用"适配器 + 插件"而不是"万能基类"来统一。

**结论：统一的是"生命周期与事件模型"，不该统一"发送语义"。流式双工（TCP/串口）、数据报（UDP）、请求响应（HTTP）、监听器（Server）是四种契约，应拆开。**

### P0 —— 重连逻辑三处重复

- `TcpConnector`：失败后指数退避重试（AutoReconnect 默认 true）；
- `TcpClientConnection`：已建立连接断开后再叠一层 `ReconnectDelay` 定时器重连；
- `TcpReconnectManager`：再叠一层指数退避，靠订阅 StateChanged 驱动。

`TcpClientComm` 的做法是把内核 AutoReconnect 关掉、再外包给 Manager——同一职责三个实现点，参数（InitialDelay/MaxDelay/MaxAttempts）三套，行为组合难以推理，也容易出现"两层同时重试"的竞态。通用库必须只保留**一个**策略点（建议保留 Manager 这一层，内核只做单次连接 + 断线通知）。

另外：退避**没有抖动（jitter）**。大量客户端同时断线重连会形成惊群，Polly / gRPC / AWS SDK 的标准做法都是 `delay = min(cap, base * 2^n) * random(0.5~1)`。

### P1 —— 全链路 byte[] 拷贝，无背压

一条消息从收到到业务手里至少 3 次拷贝：

1. 接收：`ProcessReceive` 从池缓冲拷出精确副本（Sockets/TcpSession.cs:341）；
2. 分帧：`DelimiterPacketReader.Append` 拷入半包缓存，切包再拷出（Core/DelimiterPacketReader.cs:124,80）；
3. 发送：`Send` 入队时再拷一次（Sockets/TcpSession.cs:180）。

同时：

- **`TcpSession` 发送队列无上限**（`Queue<byte[]>`，Sockets/TcpSession.cs:38），对端慢速时内存无限增长；UDP 反而有 `MaxPendingSendCount`，行为不一致。DotNetty 用高低水位（`WriteBufferHighWaterMark`）+ `IsWritable` 解决。
- **`DelimiterPacketReader` 每次从 0 重扫整个半包缓存**（Core/DelimiterPacketReader.cs:70）：一个大帧分 k 次到达时是 O(N·k)，恶意/异常对端可用"永远不发分隔符"把 CPU 拖死（超限丢弃只在 >1MB 时触发）。应记录扫描游标。
- 事件在 IO 线程直接触发，**慢订阅者会阻塞接收循环**（单在途设计的另一面）。SuperSocket 2.x / Kestrel 用 Pipe 把 IO 与消费解耦。

### P1 —— 分帧能力不完整、客户端/服务端不对称

- 库内只有单字节分隔符分帧；工业与物联网场景最常用的**长度前缀（Length-Field）分帧没有实现**，而这是 `IPacketReader` 注释里自己承诺的扩展点。
- `TcpServerComm` 有 `PacketReaderFactory`，**`TcpClientComm` 没有暴露任何分帧入口**（构造时传 null），也没有 `PacketsReceived` 事件；客户端用户只能自己在 `DataReceived` 上再糊一层分帧。同一库内体验割裂。
- `IPacketReader.TryReadPackets(byte[], offset, count)` 的"追加式"接口迫使实现内部再维护一份缓存（现状即如此）。若改为"累积缓冲区 + 游标"模型（DotNetty `Cumulation` / Pipelines `ReadOnlySequence`），可省掉一次拷贝并天然支持零拷贝切包。

### P1 —— 工程形态不是"库"

- 旧式 csproj、net452、C# 7.3：无法被 .NET 6/8 项目直接引用（只能兼容模式），无法用 `ArrayPool<T>`、`Memory<T>`、`ValueTask`、`Channel<T>`、`IAsyncDisposable`。
- **没有任何单元测试**、没有 CI、没有 NuGet 打包元数据。
- 日志硬编码 `System.Diagnostics.Trace`，无法接入宿主日志体系（对照：DotNetty 用 LibLog，SuperSocket 用 `ILogger`）。
- 串口依赖 `System.IO.Ports`（Windows 事实绑定），与 Socket 部分耦合在同一个程序集里，Linux 用户被迫带上串口代码。
- XML 文档全中文（对国内用户友好，但限制通用性）；仓库名拼写错误 `JoryCommuication`。

### P2 —— 具体实现隐患

| 位置 | 问题 |
|---|---|
| Comm/CommBase.cs:378 | `Dispose` 内 `CloseAsync().GetAwaiter().GetResult()` 同步阻塞异步；内部虽全部 ConfigureAwait(false)，仍是潜在死锁/线程池饥饿点，现代目标应提供 `IAsyncDisposable` |
| Comm/SerialComm.cs:28-37 | 用 `_opening/_writing` volatile 标记 + 字段捕获内核错误，错误到达与标记清除之间存在竞态窗口；根因是内核 `bool + 事件` API 与异步门面不匹配，内核应直接抛异常 |
| Comm/HttpComm.cs:177 | `ServicePointManager.FindServicePoint` 修改的是 **AppDomain 全局**连接租约，库内组件产生全局副作用；且每次 Open 新建 HttpClient，与"HttpClient 应长期复用"的官方指导相悖 |
| Comm/CommBase.cs:255 | SendAsync 失败既 RaiseError 又 throw，同一错误双通道上报，订阅者容易重复处理 |
| Sockets/TcpClientConnection.cs:531 | 构造时同步 `Dns.GetHostAddresses`，且只取 IPv4、一次解析永不刷新；DNS 变更/IPv6 环境失效 |
| 全库 | 无 TLS（SslStream）、无心跳/空闲检测（`LastActiveTime` 已有但无人消费）、无请求-响应关联辅助（`Task<Response> RequestAsync(timeout)`）、内核 `bool Send` 不支持取消 |

---

## 4. 开源项目对照：该抄什么、不该抄什么

| 项目 | 核心思想 | 对本项目的启示 |
|---|---|---|
| **DotNetty** | Channel + Pipeline + Handler 链；ByteBuf 池化；解码器即 Handler；水位背压 | 抄：分帧解码器族（LengthField/Delimiter/FixedLength）、高低水位、异常沿管道传播。**不抄**：完整 Pipeline 对当前规模过重，Handler 链会吃掉现有简洁性 |
| **SuperSocket 2.x** | ISession + PipeReader/Filter + 中间件 + HostBuilder/DI/ILogger | 抄：会话为中心的服务端模型（与 TcpSessionComm 思路一致）、日志抽象、IO 与业务经 Pipe 解耦。**不抄**：整套 Hosting/DI 依赖 |
| **TouchSocket** | 统一 Config + 插件（重连/心跳/分帧适配器均为插件）+ WaitingClient 请求响应 | 最接近的中文生态参照。抄：把重连、心跳、分帧做成可组合的"装饰器"而非继承；`WaitingClient` 式请求-响应等待（解决 HTTP/工控问答协议关联问题） |
| **NetCoreServer** | TcpServer/TcpClient/TcpSession + 极简 byte[] API | 证明"轻量 byte[] 库"有市场；本项目内核层已与其同水平，差距在工程化与多目标框架 |
| **System.IO.Pipelines / Kestrel** | ReadOnlySequence 零拷贝、FlushAsync 背压、IO 与解析分离 | 现代目标框架下的演进方向；net452 上无法使用，是多目标改造的最大收益点 |
| **Polly** | 策略与执行分离、指数退避 + 抖动 | 重连策略收敛为一处，并补 jitter；不必引入 Polly 依赖，抄公式即可 |

---

## 5. 通用化改造路线图

原则：**保留内核与分层，收缩门面抽象，补齐基础设施，现代化工程。** 分四阶段，每阶段独立可发布。

### 阶段 0：工程化（不改行为，收益最大）

1. 迁移 SDK 风格 csproj，多目标：`net462;netstandard2.0;net8.0`
   （net462 保底兼容现有用户；netstandard2.0 覆盖 .NET Core 2.0+；net8.0 启用现代 API）。
2. 拆包：`Jory.Communication`（核心，仅 Socket/缓冲/分帧）+ `Jory.Communication.Serial`（串口，依赖 System.IO.Ports NuGet 包）+ 可选 `Jory.Communication.Http`。
3. 日志抽象：定义 `ICommLogger`（或 net8.0 目标直接用 `ILogger`），Trace 作为默认实现；消除全局 ServicePointManager 副作用。
4. 建 xUnit 测试工程：分帧器（粘包/半包/超限/游标）、状态机并发 Open/Close、回环收发、重连退避、池租还；接 CI（GitHub Actions / GitLab CI）。
5. NuGet 元数据、README（中英）、XML 文档双语或英文、修正仓库名拼写。

### 阶段 1：收缩抽象（修 P0）

把"一个 CommBase 统吃"改为按传输语义分契约，生命周期/事件模型仍共享：

```csharp
// 共享：状态机 + 生命周期 + 错误事件（现 CommBase 的精华，去掉 SendAsync）
public abstract class ConnectionBase : IDisposable { State/StateChanged/ErrorOccurred/OpenAsync/CloseAsync ... }

// 流式双工：TCP 客户端、串口、服务端会话
public interface IStreamConnection {
    Task SendAsync(ReadOnlyMemory<byte> data, CancellationToken ct);   // 现代目标
    event EventHandler<DataReceivedEventArgs> DataReceived;
}

// 监听器：只负责 Accept，绝不继承"发送"
public interface IListener<TSession> where TSession : IStreamConnection {
    event EventHandler<TSession> SessionAccepted;
    int Broadcast(ReadOnlyMemory<byte> data);
}

// 数据报：UDP，SendTo 为一等公民
public interface IDatagramChannel {
    Task SendToAsync(ReadOnlyMemory<byte> data, IPEndPoint remote, CancellationToken ct);
    event EventHandler<DatagramReceivedEventArgs> DatagramReceived;
}

// 请求响应：HTTP 独立成类，不再伪装成流
public interface IRequestResponseClient {
    Task<byte[]> RequestAsync(RequestMessage req, CancellationToken ct);
}
```

- `HttpComm` 移出统一契约，保留 `GetAsync/PostAsync/RequestAsync`，HttpClient 改为可注入/长寿命。
- 重连收敛：`TcpConnector` 只做单次连接（删除内部退避重试），`TcpClientConnection` 删除 AutoReconnect/ReconnectTimer，重连唯一入口 `ReconnectManager`（泛化到任何 `ConnectionBase`，不限于 TCP），退避加抖动。
- 客户端补 `PacketReaderFactory` 与 `PacketsReceived`，与服务端对称。

### 阶段 2：缓冲与背压（修 P1）

1. 现代目标引入 `ArrayPool<byte>` / `ReadOnlyMemory<byte>` API 面（net462 保留 byte[] 重载），接收事件提供"精确副本"与"池租块（用后归还）"两种模式，把拷贝次数从 3 降到 0~1。
2. 分帧器改为累积缓冲 + 扫描游标模型；补齐 `LengthPrefixPacketReader`（可配 1/2/4 字节、大小端、长度含头与否、最大帧长）、`FixedLengthPacketReader`；分隔符支持多字节序列。
3. `TcpSession` 发送队列加高低水位：超高水位 `Send` 返回 false / 触发 `BackpressureChanged`，与 UDP 行为对齐。
4. 可选：接收分发经 `Channel<T>`（net8.0）解耦慢订阅者，保证每会话顺序。

### 阶段 3：通用库能力补齐（修 P2）

- TLS：`SslStream` 包装会话（客户端认证/服务端证书），作为会话装饰器。
- 心跳与空闲检测：消费 `LastActiveTime`，提供 `IdleTimeout` + 可插拔心跳负载。
- 请求-响应关联：`WaitingClient` 式 `Task<byte[]> SendAndWaitAsync(request, matchFunc, timeout)`，覆盖工控问答协议。
- 内核取消支持：`SendCoreAsync` 真正响应 ct；DNS 改异步解析、支持 IPv6、重连时重新解析。
- `IAsyncDisposable`（现代目标），Dispose 不再同步阻塞。
- 串口内核改异常语义，删除 volatile 标记捕获错误的竞态写法。

### 不建议做的

- 不要引入完整 DotNetty 式 Pipeline/Handler 链——当前规模下装饰器 + 事件足够，复杂度不成比例。
- 不要引入 DI/Hosting 框架依赖——库应保持零依赖核心。
- 不要为兼容旧 API 保留三套重连——通用库的第一批用户就是你自己，直接切干净。

---

## 6. 结论

1. **架构合理吗？** 分层与职责划分合理且高于同类自研平均水平，SAEA 内核实现规范，所有权语义清晰——骨架值得保留。不合理处集中在：门面抽象过度统一（HTTP/Server 违背契约）、重连三处重复、无背压、分帧能力单薄。
2. **能改成通用库吗？** 能，且距离不远。最大的差距不是设计而是**工程形态**：多目标框架、测试、日志抽象、NuGet 打包。按阶段 0→1→2→3 推进，阶段 0+1 完成即可作为可用的通用库发布，阶段 2+3 决定它能走多远。
3. **一句话路线：** 抄 DotNetty 的分帧与水位、抄 TouchSocket 的装饰器组合与请求等待、抄 Polly 的退避抖动、抄 SuperSocket 的日志与会话模型；保住自己已经写对的 SAEA 内核和所有权文档。