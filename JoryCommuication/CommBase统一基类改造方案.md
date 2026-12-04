# Jory.Communication 通信层统一基类改造方案

> 依据文章《C#上位机：一套通讯基类，统管 TCP / UDP / 串口 / HTTP》的核心思想，对现有 `Jory.Communication` 进行改造的方案设计（**仅方案，未落地代码**）。
>
> 目标框架：.NET Framework 4.5.2 · 语言版本：C# 7.3 · 现有实现：SAEA 异步 + 缓冲区池（高性能内核，不可回退）。

---

## 一、结论先行

1. **文章的核心价值不在"重写 TCP/UDP"，而在"统一对外契约"**：状态机、事件、发送串行化收进基类，连接细节留给子类，粘包与重连留在上层。这一点与现有库的既有分层**方向一致**，可以吸收。
2. **现有库的内核（SAEA 零拷贝 + 分段缓冲区池 + 单在途发送循环）明显优于文章示例**（`TcpClient.GetStream()` + 每次 `new byte[8192]` + `ToArray()`），**不得为套模板而回退**。
3. 因此改造采用**「契约层 CommBase + 现有内核」的增量适配**，而非文章式推倒重写。目标是让业务代码只认 `CommBase`，同时保住现有 15 项回归测试与性能特性。
4. 关键冲突点共 6 处（见第四节），其中 **同步/异步语义**、**HTTP 缺失**、**重连职责边界**、**框架/C# 语法约束** 四点是必须先行拍板的决策。

---

## 二、文章核心思想提炼

文章可归纳为五条可落地原则：

| # | 原则 | 文章原文要点 |
|---|------|------------|
| 1 | 单一抽象 | 抽 `CommBase` 基类，业务只依赖它，换协议不动业务代码 |
| 2 | 基类三职责 | 状态机（Closed→Opening→Open→Faulted）、事件（收数据/状态变化/错误）、发送串行化（`_sendLock`） |
| 3 | 模板方法 | `OpenAsync/CloseAsync/SendAsync` 先改状态再调 `XxxCoreAsync`，连接/读写细节留给子类 |
| 4 | 职责外置 | 粘包/半包交上层 `FrameDecoder`；重连只把状态打回 `Closed`，退避策略交上层管理器 |
| 5 | 取消令牌分离 | `OpenAsync(ct)` 的 `ct` 只约束打开动作；接收循环用 `LifetimeToken`，二者不混用 |

这五条中，**第 2、3、5 条是本次改造的核心**；第 1、4 条现有库已部分达成（`IPacketReader` 分包器已放上层、`TcpConnector` 已实现退避），只需"契约化 + 归位"。

---

## 三、现状盘点（现有库 vs 文章方案对照）

现有 14 个源文件、约 4200 行，四大传输已齐（TCP 客户端/服务端、UDP、串口），HTTP 缺失。

| 维度 | 文章方案 | 现有 Jory.Communication | 差距结论 |
|------|---------|------------------------|---------|
| 抽象层 | 单一 `CommBase` | 无统一基类，四类各自为政 | **缺，需新增** |
| 状态机 | 统一 `CommState` 枚举 | 碎片化：`TcpSession.IsClosed`、`TcpServer.IsActive`、`UdpEndpoint.IsOpen`、`SerialPortTransport.IsOpen` | **缺统一状态机** |
| 事件 | `DataReceived/StateChanged/ErrorOccurred` 三事件 | 命名碎片化：`DataReceived`/`PacketsReceived`/`Closed`/`Error`/`DatagramReceived`/`SendFailed`/`ReceiveFailed`/`Connected`/`SessionAccepted`/`AcceptFailed`… | **需收敛统一** |
| 发送串行化 | `SemaphoreSlim _sendLock` | 已实现且更优：队列 + `_sendActive`/`_sendInFlight` 单在途发送循环 | **已达成，保留内核** |
| 粘包/分包 | 上层 `FrameDecoder` | `IPacketReader` 接口 + `DelimiterPacketReader`，已在上层 | **已达成** |
| 重连 | 基类不做，交上层 | `TcpConnector`（指数退避）+ `TcpClientConnection`（自动重连）内建 | **能力已有，职责需归位** |
| API 风格 | `async/await` + `Task` + `ReadOnlyMemory<byte>` | SAEA 回调 + 同步 `bool Send` 入队 + 事件 | **核心冲突（见 4.2）** |
| HTTP | `HttpComm` 子类 | 无 | **缺，需新增** |
| TCP 服务端 | "不必另立基类" | `TcpServer`（AcceptAsync + 会话表）已完整 | **保留，补会话级契约** |
| 性能模型 | Stream 逐次分配缓冲 | SAEA 池 + `SegmentBufferPool` 零拷贝 | **现有更优，不得回退** |
| 目标框架 | 现代 .NET（`new()`/`SocketsHttpHandler`） | .NET Framework 4.5.2 / C# 7.3 | **语法与 API 需降级适配（见 4.6）** |

---

## 四、差距与冲突分析（六处决策点）

### 4.1 引入 CommBase 的价值与边界

**结论：值得引入，但定位是"契约层"，不是"传输内核"。**

现有库的痛点不是"不会收发"，而是**对外契约不统一**：业务若要同时驱动 TCP/UDP/串口，需写 `if (tcp) … else if (udp) … else if (serial) …`，且三类对象的打开、发送、关闭、事件签名各不相同。这正是文章要解决的"复杂度下降一个量级"。

`CommBase` 只承担三件事（与文章一致）：
- 统一状态机 `CommState`；
- 统一事件 `DataReceived` / `StateChanged` / `ErrorOccurred`；
- 统一发送入口 `SendAsync` 的串行化语义。

**不做**：连接细节（子类 `OpenCoreAsync/CloseCoreAsync/SendCoreAsync`）、粘包（仍走 `IPacketReader`）、重连（仍归 `TcpConnector`/管理器）。

### 4.2 同步/异步语义冲突（最重要）

| 对比项 | 文章 | 现有库 |
|--------|------|--------|
| 发送 | `await SendAsync(...)`，语义=**送达** | `bool Send(...)`，语义=**入队即返回** |
| 接收 | 后台 `Task.Run` 读循环 | SAEA 完成回调驱动，单在途接收 |
| 打开 | `await OpenAsync` | `Start/Open`（TCP 客户端异步、其余同步） |

现有库的发送是"入队 + 单在途发送循环"——`Send` 把负载拷贝入队即返回 `true`，真正的 `SendAsync` 由发送循环异步续接，**送达失败通过 `Closed` 事件上报**。这比文章的 `SemaphoreSlim` 串行化更高并发、更低锁竞争。

**决策：保留 SAEA 内核，`CommBase` 用 `Task` 做桥接，但明确三种 Task 的完成语义。**

| CommBase 方法 | Task 完成时机 | 桥接方式 |
|---------------|--------------|---------|
| `OpenAsync` | 连接/绑定/打开动作完成 | TCP 客户端用 `TaskCompletionSource` 桥接 `TcpConnector.Connected/ConnectFailed`；其余同步内核包装 `Task.FromResult` |
| `CloseAsync` | 内核关闭完成 | 直接调内核 `Close/Stop` 后 `Task.CompletedTask` |
| `SendAsync` | **数据已受理（入队）**，非送达 | 内核 `Send` 入队成功即 `Task.CompletedTask`；失败抛异常 |

> 语义说明：`SendAsync` 返回"已受理"而非"已送达"，与现有 `bool Send` 一致，避免破坏 SAEA 单在途发送模型；"是否送达"统一由 `Closed`/`ErrorOccurred` 表达。这与文章"投递失败通过 Closed 上报"的措辞相吻合。

### 4.3 高性能内核保留 vs 文章简化实现

**结论：保留，不回退。** 现有 `SegmentBufferPool`（分段大数组 + 块偏移租赁 + CAS）+ `SocketAsyncEventArgsPool` + 单在途收发循环是明确优于文章的资产。文章示例可作"教学版"，不可作"替换版"。改造中 `CommBase` 子类内部**委托**这些内核组件，而非重写。

### 4.4 重连职责定位

**结论：遵循文章原则——`CommBase` 不做重连，只把状态打回 `Closed`；退避/最大次数策略归上层管理器。**

现有 `TcpConnector`（指数退避：`InitialRetryDelay`→`MaxRetryDelay` 翻倍封顶）与 `TcpClientConnection`（`AutoReconnect` + `ReconnectDelay`）已经是成熟的"上层管理器"实现。改造后的定位：

- `TcpClientComm : CommBase` —— 只负责**单次连接的打开/收发/关闭**；
- `TcpClientConnection`（或新增 `TcpReconnectManager`）—— 作为**管理器**持有 `TcpClientComm`，订阅其 `StateChanged`（跌回 `Closed`）后按退避策略重建连接。

即：把"连接生命周期"与"重连策略"解耦，与文章思想对齐，同时不丢弃现有退避能力。

### 4.5 HTTP 语义差异（新增）

文章明确指出 HTTP 是**请求-响应**模型，无服务端主动推送，`SendAsync` 约定为"POST 到 BaseUrl"。现有库无 HTTP，属**纯新增**。

- `HttpComm : CommBase`，`OpenCoreAsync` 创建 `HttpClient`（4.5.2 用 `HttpClientHandler`，**无 `SocketsHttpHandler`**），`SendCoreAsync` = POST，响应体经 `DataReceived` 抛回；另提供 `GetAsync/PostAsync/RequestAsync` 拿返回值（不走 `DataReceived`）。
- 注意：4.5.2 的 `HttpClient` 已可用（现有 csproj 已引用 `System.Net.Http`），但连接池老化控制需用 `HttpClientHandler` + `ServicePointManager`，不能照抄文章的 `SocketsHttpHandler.PooledConnectionLifetime`。

### 4.6 框架 / C# 语法约束

文章代码含多处现代语法，**在 C# 7.3 / .NET Framework 4.5.2 下不能编译**，必须降级：

| 文章写法 | 4.5.2 / C# 7.3 替代 |
|---------|---------------------|
| `new()`（目标类型 new） | `new object()`、`new SemaphoreSlim(1, 1)` 等显式类型 |
| `ReadOnlyMemory<byte>` | `byte[]`（4.5.2 无 `System.Memory`，避免新增 NuGet 依赖） |
| `SocketsHttpHandler` | `HttpClientHandler`（仅 .NET Core 有 SocketsHttpHandler） |
| `is not null` | `!(x is null)` 或 `x != null` |
| `??=` | `if (x == null) x = y;` |
| `CancellationToken.None`（文章已用，可用） | 保留 |
| `SemaphoreSlim.WaitAsync`（4.5 可用） | 保留 |

结论：`CommBase` 代码骨架全部用 C# 7.3 可编译写法，见 5.2。

---

## 五、改造方案设计

### 5.1 改造后总体架构

```
CommBase (abstract)                    ← 统一契约：状态机 + 事件 + 发送串行化 + 模板方法
├─ TcpClientComm    ── 委托 → TcpSession + TcpConnector        （单次连接，不做重连）
├─ TcpServerComm    ── 委托 → TcpServer                        （监听 + 会话管理）
│     └─ 每个接入连接暴露为 TcpSessionComm : CommBase          （会话级统一视图）
├─ UdpComm          ── 委托 → UdpEndpoint                      （数据报，无连接）
├─ SerialComm       ── 委托 → SerialPortTransport              （流式，需帧协议）
└─ HttpComm         ── 新增 → HttpClient                       （请求-响应）

上层：
├─ TcpReconnectManager（由现有 TcpClientConnection 演化）      ← 重连退避策略（不在 CommBase）
└─ IPacketReader / DelimiterPacketReader                        ← 粘包分包（不在 CommBase）
```

### 5.2 CommBase 抽象（C# 7.3 骨架）

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;

namespace Jory.Communication
{
    /// <summary>通信状态机：Closed → Opening → Open → Faulted</summary>
    public enum CommState
    {
        Closed = 0,
        Opening = 1,
        Open = 2,
        Faulted = 3
    }

    /// <summary>接收数据事件参数</summary>
    public sealed class DataReceivedEventArgs : EventArgs
    {
        public DataReceivedEventArgs(byte[] data, string remote) { Data = data; Remote = remote; }
        public byte[] Data { get; }      // 本次接收的精确字节副本
        public string Remote { get; }    // 来源描述，可为 null
    }

    /// <summary>通信错误事件参数</summary>
    public sealed class CommErrorEventArgs : EventArgs
    {
        public CommErrorEventArgs(Exception error) { Error = error; }
        public Exception Error { get; }
    }

    /// <summary>
    /// 通信基类：只做状态机、事件、发送串行化三件事，连接细节交子类。
    /// </summary>
    public abstract class CommBase : IDisposable
    {
        private readonly object _stateLock = new object();
        private readonly SemaphoreSlim _lifecycleLock = new SemaphoreSlim(1, 1); // 打开/关闭互斥
        private readonly SemaphoreSlim _sendLock = new SemaphoreSlim(1, 1);      // 发送串行化
        private CancellationTokenSource _lifetimeCts;
        private CommState _state = CommState.Closed;

        protected CommBase(string name) { Name = name; }

        public string Name { get; }

        public CommState State { get { lock (_stateLock) return _state; } }

        public bool IsOpen { get { return State == CommState.Open; } }

        /// <summary>接收循环的生命周期令牌，关闭时取消</summary>
        protected CancellationToken LifetimeToken
        {
            get { return _lifetimeCts != null ? _lifetimeCts.Token : CancellationToken.None; }
        }

        public event EventHandler<DataReceivedEventArgs> DataReceived;
        public event EventHandler<CommState> StateChanged;
        public event EventHandler<CommErrorEventArgs> ErrorOccurred;

        public async Task OpenAsync(CancellationToken ct = default(CancellationToken))
        {
            await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (State == CommState.Open) return;
                SetState(CommState.Opening);

                if (_lifetimeCts != null) _lifetimeCts.Dispose();
                _lifetimeCts = new CancellationTokenSource();

                await OpenCoreAsync(ct).ConfigureAwait(false);
                SetState(CommState.Open);
            }
            catch (Exception ex)
            {
                SetState(CommState.Faulted);
                RaiseError(ex);
                throw;
            }
            finally { _lifecycleLock.Release(); }
        }

        public async Task CloseAsync()
        {
            await _lifecycleLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (State == CommState.Closed) return;
                if (_lifetimeCts != null) _lifetimeCts.Cancel();
                try { await CloseCoreAsync().ConfigureAwait(false); }
                catch (Exception ex) { RaiseError(ex); }
                finally
                {
                    if (_lifetimeCts != null) { _lifetimeCts.Dispose(); _lifetimeCts = null; }
                    SetState(CommState.Closed);
                }
            }
            finally { _lifecycleLock.Release(); }
        }

        /// <summary>发送数据；返回"已受理"（入队）而非"已送达"，送达失败经 Closed/ErrorOccurred 上报</summary>
        public async Task SendAsync(byte[] data, CancellationToken ct = default(CancellationToken))
        {
            if (data == null) throw new ArgumentNullException("data");
            if (!IsOpen) throw new InvalidOperationException(Name + " 未打开，无法发送。");

            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try { await SendCoreAsync(data, ct).ConfigureAwait(false); }
            catch (Exception ex) { RaiseError(ex); throw; }
            finally { _sendLock.Release(); }
        }

        // ---- 子类实现 ----
        protected abstract Task OpenCoreAsync(CancellationToken ct);
        protected abstract Task CloseCoreAsync();
        protected abstract Task SendCoreAsync(byte[] data, CancellationToken ct);

        // ---- 供子类上报 ----
        protected void RaiseData(byte[] data, string remote)
        {
            var handler = DataReceived;
            if (handler != null) handler(this, new DataReceivedEventArgs(data, remote));
        }

        protected void RaiseError(Exception ex)
        {
            var handler = ErrorOccurred;
            if (handler != null) handler(this, new CommErrorEventArgs(ex));
        }

        protected void SetState(CommState state)
        {
            lock (_stateLock)
            {
                if (_state == state) return;
                _state = state;
            }
            var handler = StateChanged;
            if (handler != null) handler(this, state);
        }

        /// <summary>接收循环意外退出时由子类调用，交上层决定是否重连</summary>
        protected void OnConnectionLost()
        {
            if (State == CommState.Open || State == CommState.Opening)
                SetState(CommState.Closed);
        }

        public void Dispose()
        {
            try { CloseAsync().GetAwaiter().GetResult(); }
            catch { }
            if (_lifetimeCts != null) _lifetimeCts.Dispose();
            _lifecycleLock.Dispose();
            _sendLock.Dispose();
            DisposeCore();
        }

        protected virtual void DisposeCore() { }
    }
}
```

设计说明（与文章一致的三点，另补两处 4.5.2 适配）：
1. `OpenAsync`/`CloseAsync` 用模板方法：先改状态再调 `XxxCoreAsync`，子类不维护状态。
2. `SendAsync` 用 `_sendLock` 串行化，多线程下发不交叉；但其完成语义为"已受理"，见 4.2。
3. `OpenAsync(ct)` 的 `ct` 只管打开动作；接收循环用 `LifetimeToken`，二者不混用。
4. `SendCoreAsync` 参数为 `byte[]`（非 `ReadOnlyMemory<byte>`），`State` 用锁返回（非 `lock` 表达式体），均为 C# 7.3/4.5.2 兼容写法。
5. 文章 `DataReceived` 事件参数无 `Remote`，本方案保留 `Remote`（UDP 多对端、TCP 服务端多会话均需区分来源，这是现有库已有能力，不丢弃）。

### 5.3 各子类适配方案

#### TcpClientComm（单次连接，不做重连）

```csharp
public sealed class TcpClientComm : CommBase
{
    private readonly EndPoint _endPoint;
    private TcpClientConnection _inner;   // 复用现有内核：AutoReconnect 固定 false

    // OpenCoreAsync：桥接连接成功/失败
    protected override Task OpenCoreAsync(CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>();
        _inner.Connected += c => tcs.TrySetResult(true);
        _inner.ConnectFailed += (c, ep, err, attempt) =>
            tcs.TrySetException(new SocketException((int)err));
        _inner.Start();
        // ct 注册：取消时 _inner.Stop() 并 tcs.TrySetCanceled()
        return tcs.Task;
    }
    // SendCoreAsync：入队即完成
    protected override Task SendCoreAsync(byte[] data, CancellationToken ct)
    {
        if (!_inner.Send(data)) throw new InvalidOperationException(Name + " 无可用会话。");
        return Task.FromResult(true);
    }
}
```

重连归位：`TcpClientComm` 的 `AutoReconnect` 固定为 `false`；上层用现有 `TcpClientConnection`（`AutoReconnect = true`）作为管理器，或新增 `TcpReconnectManager` 订阅 `StateChanged` 驱动重连。

#### TcpServerComm / TcpSessionComm（服务端 + 会话视图）

- `TcpServerComm : CommBase` 委托 `TcpServer`：`OpenCoreAsync` = `Bind/Listen`（同步包装），`SendAsync` 无意义（广播需额外 API），故 `SendCoreAsync` 抛 `NotSupportedException` 并保留服务端原有 `Broadcast` 语义。
- 每个接入连接用 `TcpSessionComm : CommBase` 包装一个 `TcpSession`，`DataReceived`/`StateChanged` 映射会话事件。服务端在 `SessionAccepted` 里创建 `TcpSessionComm` 交由业务使用。

#### UdpComm（数据报，无连接）

```csharp
public sealed class UdpComm : CommBase
{
    private UdpEndpoint _inner;
    // OpenCoreAsync = _inner.Open()（同步包装）；CloseCoreAsync = _inner.Close()
    // SendCoreAsync = 固定远端则 _inner.Send(data)，否则需显式 SendToAsync 重载
    // DatagramReceived → RaiseData(packet.Payload, packet.RemoteEndPoint.ToString())
}
```

UDP 的"无连接"与 `CommState.Open` 的映射：`Open` 表示"本地端口已绑定可收发"，非"与对端建立连接"，与现有 `UdpEndpoint.IsOpen` 一致。多对端发送保留 `SendToAsync` 重载，不塞进基类。

#### SerialComm（流式，需帧协议）

```csharp
public sealed class SerialComm : CommBase
{
    private SerialPortTransport _inner;
    // OpenCoreAsync = _inner.Open(portName, settings)（同步包装）
    // SendCoreAsync = _inner.Write(data)
    // DataReceived → RaiseData(data, portName)
}
```

串口底层 `SerialPort.DataReceived` 事件在 IO 线程触发，映射到 `CommBase.RaiseData` 后，业务仍须注意 UI 线程 `Invoke`（与文章"线程"坑一致）。

#### HttpComm（新增）

```csharp
public sealed class HttpComm : CommBase
{
    private readonly string _baseUrl;
    private HttpClient _http;
    // OpenCoreAsync：new HttpClient(new HttpClientHandler()) + Timeout
    // SendCoreAsync：PostAsync(_baseUrl, content) → 响应体 RaiseData
    // GetAsync/PostAsync/RequestAsync：直接 await 拿 byte[] 返回值（不走 DataReceived）
}
```

### 5.4 统一契约映射表

| 子类 | `OpenAsync` 语义 | `SendAsync` 语义 | `DataReceived` 来源 | `Remote` 取值 |
|------|-----------------|-----------------|--------------------|--------------|
| TcpClientComm | 与对端建立 TCP 连接 | 入队发送 | 会话原始字节 | 对端 `EndPoint` |
| TcpSessionComm | （会话已建立） | 入队发送 | 会话原始字节 | 对端 `EndPoint` |
| TcpServerComm | 绑定 + 监听 | 不支持（抛异常） | 不适用 | — |
| UdpComm | 绑定本地端口 | 入队到固定远端 | 数据报 | 来源 `EndPoint` |
| SerialComm | 打开串口 | 同步写出 | 串口原始字节 | 端口名 |
| HttpComm | 创建 HttpClient | POST 到 BaseUrl | 响应体 | BaseUrl |

### 5.5 兼容层与迁移策略（非破坏性）

**原则：现有公开类全部保留，作为"内核 + 兼容 API"，`CommBase` 作为新的统一契约叠加其上。** 不删、不改既有签名，避免破坏 15 项回归测试与 Demo。

- 现有 `TcpClientConnection`/`TcpServer`/`UdpEndpoint`/`SerialPortTransport`/`TcpSession` 保持公开、行为不变；
- 新增 `CommBase` 及 `*Comm` 适配子类，通过组合（非继承改造）复用内核；
- 迁移期两类 API 并存：新代码用 `CommBase`，旧代码继续用原有类型；`[Obsolete]` 别名在**确认库外引用清零后**再补。

---

## 六、对现有调用方的影响评估

### 6.1 库内调用方

| 调用方 | 使用方式 | 本次改造影响 |
|--------|---------|-------------|
| `Tests/Communication.Tests`（15 项回归） | 直接 `new TcpServer/TcpClientConnection/UdpEndpoint/SegmentBufferPool/DelimiterPacketReader` | **零影响**（不删不改既有 API） |
| `Jory.CommonDemo`（WPF 演示） | 四个面板直用 `TcpServer/TcpClientConnection/UdpEndpoint` + 三种分包 | **零影响**，后续可选迁移到 `CommBase` 演示统一契约 |

### 6.2 库外引用方

`bin/Release` 存在历史 `UEM.Communication.dll`（改名前的旧程序集），说明**存在仓库外的 UEM 项目引用**，其调用点无法从本仓库判断。因此：

- 改造必须**保持程序集名 `Jory.Communication`、命名空间 `Jory.Communication.*`、既有公开成员签名不变**；
- 任何既有类的签名变更或删除，都必须按"先 `[Obsolete]` 过渡 → 观察 → 删除"三步走（沿用本仓库对 `Functions.cs` 的既有约定）。

### 6.3 破坏性变更清单（本次方案引入的）

| 项 | 类型 | 说明 |
|----|------|------|
| 新增 `CommBase`/`CommState`/`DataReceivedEventArgs`/`CommErrorEventArgs` | 纯新增 | 无破坏 |
| 新增 `*Comm` 适配子类 | 纯新增 | 无破坏 |
| `TcpClientConnection` 语义微调（若采用"重连管理器"拆分） | 潜在 | 仅在后续阶段以新增类型承载重连，原类型保留，不破坏 |
| 框架升级（4.5.2 → 多目标 / netstandard2.0） | 独立决策 | **不在本方案默认范围**，见 6.4 |

### 6.4 框架升级是否纳入（待拍板）

现有库为 .NET Framework 4.5.2 + C# 7.3。用户环境约束为"C# 7.3 语法 / .NET 8 SDK"——二者可并存（`.NET 8 SDK` 下用 `LangVersion=7.3` 编译旧目标框架）。本方案**默认不升框架**，理由：

1. 升级框架是**跨库的破坏性动作**，UEM 引用方若仍跑 .NET Framework，升级即断链；
2. `CommBase` 契约层的全部能力（`async/await`、`SemaphoreSlim`、`HttpClient`）在 4.5.2 均可用。

**备选**：若确需跨平台/新框架，可评估 `netstandard2.0` 多目标（同时兼容 .NET Framework 4.6.1+ 与 .NET Core/8），但会引入 `System.Memory` 等依赖，需单独评估。此项列为待决策，不在本方案默认实施。

---

## 七、分阶段实施计划

| 阶段 | 内容 | 交付与验收 | 破坏性 |
|------|------|-----------|--------|
| P0 | 契约冻结：`CommBase`/`CommState`/事件参数评审定稿 | 本方案 5.2 代码评审通过 | 无 |
| P1 | 落地 `CommBase` + 状态机 + 事件 + `SendAsync` 骨架 | 编译通过（4.5.2 / C# 7.3），XML 注释 0 警告 | 无（纯新增） |
| P2 | `TcpClientComm`/`UdpComm`/`SerialComm` 适配现有内核 | 三个子类编译 + 单元用例 | 无 |
| P3 | `TcpServerComm` + `TcpSessionComm` 会话视图 | 服务端会话以 `CommBase` 暴露 | 无 |
| P4 | 新增 `HttpComm`（`HttpClientHandler`） | 编译 + GET/POST 用例 | 无 |
| P5 | 重连职责归位：`TcpReconnectManager`（演化自 `TcpClientConnection`） | 重连策略与 `CommBase` 解耦 | 潜在（原类型保留） |
| P6 | 回归：`Tests/Communication.Tests` 15 项全过 + 新增 `CommBase` 用例 | 全绿 | — |
| P7 | Demo 迁移示例 + README/文档同步 | 演示统一契约 | — |
| P8 | 旧 API `[Obsolete]` 过渡（确认库外引用后） | 逐项标注 | 编译警告 |

> 建议 P1–P4 为**一个可独立交付的闭环**（"业务只认 CommBase"即可达成），P5–P8 按需推进。

---

## 八、风险与注意事项

1. **发送语义易被误读**：`SendAsync` 是"已受理"非"已送达"，需在 XML 注释与文档中反复强调，避免业务误以为 await 返回即送达。
2. **事件线程模型**：所有事件在后台线程触发（SAEA/串口 IO/HTTP 线程），业务更新 UI 必须 `Invoke/Dispatcher`。`CommBase` 不主动切换上下文（与现有库一致，不加隐式同步上下文）。
3. **取消令牌混用**：严格区分 `OpenAsync(ct)` 的打开令牌与接收循环的 `LifetimeToken`（文章坑 6、原则 5）。
4. **性能不回退承诺**：`CommBase` 是薄适配，`SendAsync` 的一次 `SemaphoreSlim.WaitAsync` + 入队开销须在 P6 用并发发送用例验证，确保不劣于直接 `Send`。
5. **UDP 无连接语义**：`CommState.Open` 对 UDP 表示"已绑定"而非"已连接"，业务不得用 `IsOpen` 判断对端可达性。
6. **C# 7.3 语法红线**：落地代码禁止 `new()`/`is not`/`??=`/`ReadOnlyMemory`/`SocketsHttpHandler` 等，CI 可用 `LangVersion=7.3` 强制。
7. **目录名拼写**：现有目录 `JoryCommuication` 少一个 `n`，属历史遗留；本次不强制改（改目录会动 csproj/slnx 引用），仅记录备查。

---

## 九、待决策问题清单（需拍板后进入 P1）

1. **发送语义**：`SendAsync` 定为"已受理（入队）"（推荐，兼容现有 `bool Send`）还是"已送达"（需给发送包挂 `TaskCompletionSource`，复杂度上升）？
2. **HTTP 是否纳入本期**：`HttpComm` 属纯新增，与现有 TCP/UDP/串口无耦合，可独立后置。
3. **重连拆分方式**：新增 `TcpReconnectManager` 承载重连（推荐），还是保留 `TcpClientConnection` 现状仅做 `CommBase` 包装？
4. **框架范围**：默认维持 .NET Framework 4.5.2 / C# 7.3，是否评估 `netstandard2.0` 多目标？
5. **服务端广播 API**：`TcpServerComm` 的群发是否纳入统一契约，还是保留服务端专有方法？

---

## 十、落地记录（P0–P6 已实施）

> 本节记录实际落地结果。决策采用第九节各问题的**推荐项**：发送语义=已受理、HTTP 纳入本期、重连由新增 `TcpReconnectManager` 承载、框架维持 4.5.2 / C# 7.3、服务端群发以专有方法 `Broadcast` 提供。

### 10.1 新增文件清单

全部位于 `JoryCommuication/Comm/`，命名空间统一为 `Jory.Communication`（业务侧只需 `using Jory.Communication;`）：

| 文件 | 内容 | 对应方案 |
|------|------|---------|
| `CommBase.cs` | `CommState` + `DataReceivedEventArgs` + `CommErrorEventArgs` + `CommBase` | 5.2 |
| `TcpClientComm.cs` | 委托 `TcpClientConnection`，`AutoReconnect` 固定 false | 5.3 |
| `TcpServerComm.cs` | 委托 `TcpServer`，`SendAsync` 抛 `NotSupportedException` + `Broadcast` | 5.3 |
| `TcpSessionComm.cs` | 会话级统一视图 + `SessionPacketsEventArgs` | 5.3 |
| `UdpComm.cs` | 委托 `UdpEndpoint`，保留 `SendToAsync`/组播 API | 5.3 |
| `SerialComm.cs` | 委托 `SerialPortTransport` | 5.3 |
| `HttpComm.cs` | `HttpClientHandler` + `ServicePoint.ConnectionLeaseTimeout` | 4.5 |
| `TcpReconnectManager.cs` | 指数退避重连管理器 | P5 |

既有 14 个源文件**零改动**（`git status` 仅显示 csproj 与测试文件的修改）。

### 10.2 与方案的偏差及理由（8 处）

| # | 偏差 | 理由 |
|---|------|------|
| 1 | `Task.FromResult(true)` 取代 `Task.CompletedTask` | **4.5.2 无 `Task.CompletedTask`（4.6 才引入）**，方案 4.6 表格漏列此项 |
| 2 | `TaskCompletionSource` 未启用 `RunContinuationsAsynchronously` | 该选项同为 4.6 新增，4.5.2 不可用 |
| 3 | `Dispose` 不显式释放两个 `SemaphoreSlim` | 未访问 `AvailableWaitHandle` 时不持有非托管资源；显式释放会让并发在途的 `Release()` 抛 `ObjectDisposedException` |
| 4 | `OpenAsync` 取消时落 `Closed` 且不报错，其余异常才落 `Faulted` + `ErrorOccurred` | 方案骨架把取消也归入 `Faulted`，语义上取消不应算故障 |
| 5 | `OpenAsync` 成功后仅当状态仍为 `Opening` 才置 `Open` | 防止"打开过程中对端已断开"被强行覆盖成 `Open` |
| 6 | 新增 `protected MarkEstablished()` | `TcpSessionComm` 的会话由服务端建立，需要一个合规入口直接置 `Open`，避免在构造期跑异步打开流程 |
| 7 | `HttpComm` 增补 `PooledConnectionLifetime` 与 `Expect100Continue`（默认 false） | 前者是 `SocketsHttpHandler.PooledConnectionLifetime` 在 4.5.2 的等价物；后者省去一次 100-continue 往返 |
| 8 | `TcpServerComm` 补 `Broadcast`/`BroadcastAsync` | 方案要求"保留服务端原有 Broadcast 语义"，但内核 `TcpServer` 原本并无该方法，属补齐而非搬运 |

### 10.3 验收结果

| 项 | 结果 |
|----|------|
| `Jory.Communication` 编译（v4.5.2 / LangVersion 7.3） | **0 警告 0 错误** |
| `Tests/Communication.Tests` | **20/20 通过**（原 15 项 + 新增 5 项） |
| `Jory.Common` 与其余测试工程 | 编译通过 |
| `Jory.CommonDemo`（WPF） | 未纳入验证：传统 WPF 工程的 XAML 编译目标需 Visual Studio 的 WPF targets，`dotnet build` 无法驱动（既有工具链限制，与本次改造无关） |

新增 5 项用例：`CommBase TCP 客户端/服务端回显`、`CommBase 状态机与错误契约`、`UdpComm 数据报收发`、`HttpComm GET/POST 与 SendAsync`、`TcpReconnectManager 断线重连`。

> HTTP 用例内置了一个自行解析请求头的极简服务端（`MiniHttpServer`），以避开 `HttpListener` 在非管理员账号下的 URL ACL 限制。

### 10.4 遗留与提示

1. **P7（Demo 迁移）未做**：`Jory.CommonDemo` 仍是旧 API 演示，可选后续补一个"只认 `CommBase`"的面板。
2. **P8（`[Obsolete]` 过渡）未做**：按方案要求，需先确认库外 UEM 引用清零。
3. **`DataReceivedEventArgs` 命名冲突提示**：`System.Diagnostics` 下已有同名类型。消费者若同时 `using System.Diagnostics;` 与 `using Jory.Communication;` 并显式书写该类型名，会触发 CS0104；用 lambda 推断参数类型则无影响。若实际反馈为痛点，可评估改名为 `CommDataReceivedEventArgs`。
4. **串口无 Closed 事件**：`SerialPortTransport` 不提供关闭通知，`SerialComm` 以"错误后 `IsOpen` 为 false"作为掉线启发式判断，热插拔场景需业务侧配合重试。

