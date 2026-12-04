# Jory.Communication

一个面向 **.NET Framework 4.6.2** 的轻量级通信库，统一封装 **TCP 客户端 / TCP 服务端 / UDP / 串口** 四种通信方式，并提供：

- 统一的**生命周期状态机**（`Closed → Opening → Open → Faulted`）与 `OpenAsync` / `CloseAsync` / `Dispose` 语义
- 基于**事件**的接收模型，所有通信类型共享一致的状态、错误与释放约定
- 可插拔的**分包器**（分隔符 / 长度前缀 / 定长帧），自动处理 TCP 粘包与拆包
- 独立的**重连管理器**（指数退避 + 随机抖动），不污染单次连接对象
- 可替换的**日志门面**，默认输出到 `System.Diagnostics.Trace`，可无缝接入 NLog / log4net / Microsoft.Extensions.Logging
- 基于 `SocketAsyncEventArgs` 的高性能内核、缓冲区池与发送背压控制

> 设计原则：**一个类只做一件事**。连接对象不负责重连，不负责分包，不负责业务帧解析；这些职责分别由 `ReconnectManager`、`IPacketReader` 和上层业务承担。

---

## 目录

- [环境要求](#环境要求)
- [获取与引用](#获取与引用)
- [快速开始](#快速开始)
  - [TCP 服务端](#tcp-服务端)
  - [TCP 客户端](#tcp-客户端)
- [核心概念](#核心概念)
  - [生命周期与状态机](#生命周期与状态机)
  - [线程模型](#线程模型)
  - [发送语义：入队而非送达](#发送语义入队而非送达)
  - [分包与粘包](#分包与粘包)
  - [错误处理与重连职责](#错误处理与重连职责)
- [模块用法](#模块用法)
  - [1. TCP 客户端 TcpClientComm](#1-tcp-客户端-tcpclientcomm)
  - [2. TCP 服务端 TcpServerComm / TcpSessionComm](#2-tcp-服务端-tcpservercomm--tcpsessioncomm)
  - [3. UDP 通信 UdpComm](#3-udp-通信-udpcomm)
  - [4. 串口通信 SerialComm](#4-串口通信-serialcomm)
  - [5. 分包器 IPacketReader](#5-分包器-ipacketreader)
  - [6. 自动重连 ReconnectManager](#6-自动重连-reconnectmanager)
  - [7. 日志 Log / ILogger](#7-日志-log--ilogger)
  - [8. 底层内核（高级）](#8-底层内核高级)
- [API 速查](#api-速查)
- [完整示例：行协议 Echo 客户端/服务端](#完整示例行协议-echo-客户端服务端)
- [常见问题与注意事项](#常见问题与注意事项)
- [项目结构](#项目结构)
- [构建](#构建)
- [许可证](#许可证)

---

## 环境要求

| 依赖 | 说明 |
|------|------|
| .NET Framework 4.6.2 | 项目以 `TargetFrameworkVersion=v4.6.2` 编译 |
| C# 7.3 | 项目 `LangVersion=7.3`；调用方可使用更高版本 |
| Visual Studio 2017+ | 工程为旧式 `.csproj`（MSBuild 15.0 格式） |

本库**无第三方运行时依赖**。

---

## 获取与引用

当前未发布 NuGet 包，通过源码引用：

1. **项目引用（推荐）**：在解决方案中“添加现有项目”，选择
   `Jory.Communication/Jory.Communication.csproj`，然后目标项目“添加引用 → 项目”。
2. **程序集引用**：编译后引用 `Jory.Communication.dll`。

主要命名空间：

| 命名空间 | 内容 |
|----------|------|
| `Jory.Communication` | 所有门面类、契约接口、事件参数、分包器 |
| `Jory.Communication.Serial` | `SerialPortSettings`、`SerialPortTransport` |
| `Jory.Communication.Logging` | `Log`、`ILogger`、`ILoggerFactory`、`LogLevel` |
| `Jory.Communication.Sockets` | 底层 Socket 内核（`TcpServer`、`TcpSession`、`UdpEndpoint` 等） |
| `Jory.Communication.Buffers` | 缓冲区池（`ByteArrayPool`、`SegmentBufferPool`） |

---

## 快速开始

### TCP 服务端

按下回车分隔文本行，收到后原样回显：

```csharp
using System;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;

class Program
{
    static async Task Main()
    {
        var server = new TcpServerComm(new IPEndPoint(IPAddress.Any, 9000));

        // 每个新连接都会调用一次工厂，得到独立的分包器实例
        server.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

        server.SessionAccepted += (sender, session) =>
        {
            Console.WriteLine("新连接：" + session.RemoteEndPoint);

            session.PacketsReceived += async (s, e) =>
            {
                foreach (byte[] packet in e.Packets)
                {
                    string text = Encoding.UTF8.GetString(packet);

                    try
                    {
                        // 回显：原样写回，并补回被分包器剔除的 '\n'
                        await session.SendAsync(Encoding.UTF8.GetBytes("echo: " + text + "\n"));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("发送失败：" + ex.Message);
                    }
                }
            };

            session.ErrorOccurred += (s, e) =>
                Console.WriteLine("会话错误：" + e.Error.Message);
        };

        server.ErrorOccurred += (s, e) =>
            Console.WriteLine("服务端错误：" + e.Error.Message);

        await server.OpenAsync();
        Console.WriteLine("监听：" + server.LocalEndPoint);
        Console.WriteLine("按回车退出...");
        Console.ReadLine();

        await server.CloseAsync();
    }
}
```

> 服务端没有“单一对端”的发送语义：给单个会话发消息用 `session.SendAsync(...)`，
> 给所有人发消息用 `server.Broadcast(...)`。

### TCP 客户端

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;

class Program
{
    static async Task Main()
    {
        var client = new TcpClientComm("127.0.0.1", 9000);
        client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

        client.StateChanged += (s, state) => Console.WriteLine("状态：" + state);
        client.ErrorOccurred += (s, e) => Console.WriteLine("错误：" + e.Error.Message);

        client.PacketsReceived += (s, e) =>
        {
            foreach (byte[] packet in e.Packets)
                Console.WriteLine("收到：" + Encoding.UTF8.GetString(packet));
        };

        await client.OpenAsync();
        Console.WriteLine("已连接，输入内容后回车发送（输入 exit 退出）");

        string line;
        while ((line = Console.ReadLine()) != null && line != "exit")
            await client.SendAsync(Encoding.UTF8.GetBytes(line + "\n"));

        await client.CloseAsync();
    }
}
```

---

## 核心概念

### 生命周期与状态机

所有通信类型都实现 [`IComm`](Core/Contracts.cs)，共享同一套状态：

```
Closed ──OpenAsync──> Opening ──成功──> Open
   ^                     │                │
   │                     └──失败/取消──> Closed / Faulted
   └────────CloseAsync───┴────────────────┘
```

| 状态 | 含义 |
|------|------|
| `Closed` | 未占用任何资源，可再次打开 |
| `Opening` | 正在连接 / 绑定 / 创建客户端 |
| `Open` | 可收发数据（UDP 仅表示本地已绑定） |
| `Faulted` | 打开失败或运行中出现不可恢复故障，需上层决定是否重建 |

约定：

- `OpenAsync(ct)` 的取消令牌**只约束本次打开动作**，不影响之后的接收循环；取消会导致状态回到 `Closed`。
- `CloseAsync()` 是幂等的；关闭过程中的异常通过 `ErrorOccurred` 上报，**不会向外抛出**。
- `Dispose()` 会先同步关闭，再释放事件与底层资源；重复调用无副作用。
- 打开失败时 `OpenAsync` 会抛出异常，同时把状态置为 `Faulted` 并触发 `ErrorOccurred`。

### 线程模型

所有事件都在**后台线程 / IO 线程**上触发，库**不会切换同步上下文**。WPF / WinForms 更新 UI 时必须自行 `Dispatcher.Invoke` / `Control.Invoke`。

| 事件 | 触发线程 |
|------|----------|
| `DataReceived` / `PacketsReceived` | TCP 接收线程；串口 IO 线程 |
| `DatagramReceived` | UDP 接收线程 |
| `SessionAccepted` | 服务端接受连接的线程 |
| `StateChanged` / `ErrorOccurred` | 触发状态变化 / 错误的线程 |
| `BackpressureChanged` | IO 完成线程（发送队列水位变化时） |

事件处理器内部抛出的异常会被库捕获，并转投到 `ErrorOccurred`（避免一个订阅者拖垮接收循环）。因此事件回调应尽量短小，耗时处理请自行投递到线程池或专用队列。

### 发送语义：入队而非送达

`SendAsync` 完成只表示数据**已被底层入队**，不保证已经写入网卡或对端已收到。真正的写入失败会通过 `ErrorOccurred` / `StateChanged` 上报。

TCP 与串口都内置发送队列与背压控制：

- `IsWritable`：当前能否接受新数据
- `PendingSendBytes`：尚未写出的积压字节数
- `BackpressureChanged`：可写状态变化时触发

```csharp
client.BackpressureChanged += (s, writable) =>
{
    if (writable) ResumeProducer();
    else PauseProducer();      // 消费者跟不上，暂停生产
};

if (client.IsWritable)
    await client.SendAsync(data);
```

TCP 会话默认积压上限为 4 MB（`TcpSession.DefaultMaxPendingSendBytes`），超过后 `SendAsync` 抛 `InvalidOperationException`。可通过 `session.Session.MaxPendingSendBytes` 调整。

> 注意：`SendAsync` **不负责分帧**。如果协议要求带分隔符或长度头，请把完整帧拼好后一次发送。

### 分包与粘包

TCP 与串口是字节流，一次 `DataReceived` 只是随机切片。配置 `IPacketReader` 后：

- `DataReceived` 仍会触发，携带原始切片；
- `PacketsReceived` 在解析出一个及以上**完整包**时触发，每个包是独立数组，可长期持有。

```csharp
client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');
```

工厂在**每次连接成功时调用一次**，产生的实例随会话释放；因此重连后不会残留上一次的半包数据。未配置工厂时只触发 `DataReceived`。

### 错误处理与重连职责

- 连接对象**不做自动重连**，断线后状态跌回 `Closed`，由上层决定是否重建。
- 需要自动重连时用 [`ReconnectManager`](#7-自动重连-reconnectmanager) 包裹连接对象。
- `ErrorOccurred` 无订阅者时，库会降级为一条警告日志，不会抛出或崩溃进程。

---

## 模块用法

### 1. TCP 客户端 TcpClientComm

单次连接的完整封装，适合“连接 → 收发 → 关闭”的明确生命周期。

```csharp
using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication;

// 方式一：主机 + 端口（支持域名）
var client = new TcpClientComm("example.com", 9000, name: "订单服务");

// 方式二：直接给端点
var client2 = new TcpClientComm(new IPEndPoint(IPAddress.Loopback, 9000));

// 以下配置必须在 OpenAsync 之前设置
client.ConnectTimeout = 5000;                                 // 连接超时（毫秒），<=0 不限制
client.ReceiveBufferSize = 16 * 1024;                         // 单次接收缓冲
client.PacketReaderFactory = () => new LengthPrefixPacketReader(4);
client.ConnectPayload = Encoding.UTF8.GetBytes("HELLO\r\n");  // 连接成功后立即发送
client.Tag = new { OrderId = 123 };                           // 业务附加数据

client.DataReceived += (s, e) =>
    Console.WriteLine("原始 " + e.Data.Length + " 字节，来自 " + e.Remote);

client.PacketsReceived += (s, e) =>
{
    foreach (byte[] packet in e.Packets)
        Console.WriteLine("完整包 " + packet.Length + " 字节");
};

client.StateChanged += (s, state) => Console.WriteLine("状态：" + state);
client.ErrorOccurred += (s, e) => Console.WriteLine("错误：" + e.Error.Message);
client.BackpressureChanged += (s, writable) => Console.WriteLine("可写：" + writable);

try
{
    using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        await client.OpenAsync(cts.Token);     // 超时/取消只影响本次连接

    Console.WriteLine("对端：" + client.Session.RemoteEndPoint);
    Console.WriteLine("可写：" + client.IsWritable + "，积压：" + client.PendingSendBytes);

    await client.SendAsync(Encoding.UTF8.GetBytes("ping"));
}
catch (SocketException ex)
{
    Console.WriteLine("连接失败：" + ex.SocketErrorCode);
}
catch (OperationCanceledException)
{
    Console.WriteLine("连接被取消");
}
finally
{
    await client.CloseAsync();
    client.Dispose();
}
```

要点：

- `OpenAsync` 只在**连接成功**后完成；连接被拒绝抛 `SocketException`，取消抛 `OperationCanceledException`。
- `ConnectPayload` 用于“连上就发握手包”的设备协议。
- `IsConnected` 表示当前是否持有可用会话，`IsOpen` 表示门面是否处于 `Open` 状态，两者通常一致，但断线瞬间可能有一帧的差异。
- 需要断线自动重连时，不要自己写循环，使用 `ReconnectManager`。

### 2. TCP 服务端 TcpServerComm / TcpSessionComm

`TcpServerComm` 负责监听与接受连接；每个接入连接被包装成 `TcpSessionComm`（实现 `IStreamConnection`）。

```csharp
using System;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;

var server = new TcpServerComm(new IPEndPoint(IPAddress.Any, 9000), "设备网关");

// 打开前设置
server.Backlog = 512;                    // 监听队列
server.ReceiveBufferSize = 16 * 1024;
server.NoDelay = true;                   // 禁用 Nagle，低延迟协议建议开启
server.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

server.AcceptFailed += (s, error) =>
    Console.WriteLine("接受连接失败（服务端会自动继续接受）：" + error);

server.SessionAccepted += (s, session) =>
{
    Console.WriteLine("接入：" + session.SessionId + " / " + session.RemoteEndPoint);

    session.DataReceived += (sender, e) =>
        Console.WriteLine("原始数据：" + e.Data.Length + " 字节");

    session.PacketsReceived += async (sender, e) =>
    {
        foreach (byte[] packet in e.Packets)
        {
            string cmd = Encoding.UTF8.GetString(packet);
            try
            {
                await session.SendAsync(Encoding.UTF8.GetBytes("ACK:" + cmd + "\n"));
            }
            catch (Exception ex)
            {
                Console.WriteLine("会话发送失败：" + ex.Message);
            }
        }
    };

    session.StateChanged += (sender, state) =>
    {
        if (state == CommState.Closed)
            Console.WriteLine("断开：" + session.RemoteEndPoint);
    };

    session.ErrorOccurred += (sender, e) =>
        Console.WriteLine("会话错误：" + e.Error.Message);
};

await server.OpenAsync();
Console.WriteLine("监听端点：" + server.LocalEndPoint);   // 端口传 0 时这里回填实际端口

// 单播
TcpSessionComm first = server.Sessions.FirstOrDefault();
if (first != null)
    await first.SendAsync(Encoding.UTF8.GetBytes("welcome\n"));

// 广播：返回成功入队的会话数量
int queued = server.Broadcast(Encoding.UTF8.GetBytes("server notice\n"));
Console.WriteLine("广播入队会话数：" + queued);

// 关闭时停止监听，并关闭全部会话
await server.CloseAsync();
server.Dispose();
```

要点：

- **`SessionAccepted` 必须被订阅**。没有订阅者时，服务端会立即关闭新会话，避免句柄泄漏。
- `session` 创建时连接已建立，状态初始就是 `Open`，对其调用 `OpenAsync` 是空操作。
- 会话关闭后，会自动从 `server.Sessions` 中移除。
- `BroadcastAsync` 只是 `Broadcast` 的异步包装，语义仍是“已入队”。
- `session.Session` 暴露底层 `TcpSession`，可读取 `Id`、`LastActiveTime`、`Tag`，并调整 `MaxPendingSendBytes`。
- 会话视图不拥有底层套接字；`session.Dispose()` 会触发 `CloseAsync` 关闭会话，随后由服务端完成清理。

### 3. UDP 通信 UdpComm

`UdpComm` 同时覆盖服务端、客户端、广播与组播。`Open` 表示**本地端口已绑定**，不代表对端可达。

#### 3.1 无固定远端（服务端 / 多对端）

```csharp
using System;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;
using Jory.Communication.Sockets;

var udp = new UdpComm(5000);                      // 绑定 0.0.0.0:5000
udp.ReceiveBufferSize = 64 * 1024;                // 小于数据报长度会截断
udp.MaxPendingSendCount = 1024;                   // 发送队列上限

udp.DatagramReceived += async (s, e) =>
{
    string text = Encoding.UTF8.GetString(e.Payload);
    Console.WriteLine("来自 " + e.RemoteEndPoint + "：" + text);

    try
    {
        // 回发到来源端点：先构造 UdpPacket
        var reply = new UdpPacket(e.RemoteEndPoint, Encoding.UTF8.GetBytes("ACK:" + text));
        await udp.ReplyAsync(reply);
    }
    catch (Exception ex)
    {
        Console.WriteLine("回复失败：" + ex.Message);
    }
};

udp.ErrorOccurred += (s, e) => Console.WriteLine("UDP 错误：" + e.Error.Message);

await udp.OpenAsync();
Console.WriteLine("绑定：" + udp.LocalEndPoint);
Console.WriteLine("积压数据报：" + udp.PendingSendCount);

// 主动发给任意远端
await udp.SendToAsync(
    Encoding.UTF8.GetBytes("hello"),
    new IPEndPoint(IPAddress.Parse("192.168.1.20"), 6000));

await udp.CloseAsync();
```

#### 3.2 固定远端（客户端）

构造时指定 `defaultRemote`，打开时会一并 `Connect`，之后可直接 `SendAsync`：

```csharp
var client = new UdpComm(0, new IPEndPoint(IPAddress.Loopback, 5000));
await client.OpenAsync();

await client.SendAsync(Encoding.UTF8.GetBytes("ping"));   // 发给固定远端
```

> 固定远端模式下再对**其他**端点调用 `SendToAsync`，会抛 `InvalidOperationException`（端点已连接固定远端）。

#### 3.3 广播

```csharp
var broadcaster = new UdpComm(0);
broadcaster.EnableBroadcast = true;      // 必须在 Open 之前设置
await broadcaster.OpenAsync();

await broadcaster.SendToAsync(
    Encoding.UTF8.GetBytes("DISCOVER"),
    new IPEndPoint(IPAddress.Broadcast, 5000));
```

#### 3.4 组播

```csharp
var group = IPAddress.Parse("239.0.0.1");
int port = 5000;

var receiver = new UdpComm(new IPEndPoint(IPAddress.Any, port));
receiver.ReuseAddress = true;            // 多个进程监听同一组播端口时必须开启
await receiver.OpenAsync();
receiver.JoinMulticastGroup(group);      // 也可传本地网卡地址指定出口

receiver.DatagramReceived += (s, e) =>
    Console.WriteLine("组播：" + Encoding.UTF8.GetString(e.Payload));

var sender = new UdpComm(0);
await sender.OpenAsync();
await sender.SendToAsync(Encoding.UTF8.GetBytes("MULTICAST"),
    new IPEndPoint(group, port));
```

UDP 特性说明：

- 单次接收缓冲默认 8192 字节；超过缓冲的数据报会被截断，并通过 `ErrorOccurred`（`SocketError.MessageSize`）上报。
- 单次发送队列积压达到 `MaxPendingSendCount`（默认 1024）时，新数据报不会入队，发送方法抛 `InvalidOperationException`。
- 单个数据报发送失败不会关闭通道，只上报错误，后续发送继续可用。
- 单个数据报负载上限为 65507 字节，超过会抛 `ArgumentOutOfRangeException`。
- `ReplyAsync(UdpPacket)` 是“收到即回”的便捷方法，目标端点取 `UdpPacket.RemoteEndPoint`。

### 4. 串口通信 SerialComm

```csharp
using System;
using System.IO.Ports;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;
using Jory.Communication.Serial;

var settings = new SerialPortSettings
{
    BaudRate = 9600,
    DataBits = 8,
    Parity = Parity.None,
    StopBits = StopBits.One,
    Handshake = Handshake.None,
    DtrEnable = true,          // 部分 USB 转串口设备必须置位
    RtsEnable = false,
    ReadTimeout = 500,
    WriteTimeout = 3000,
    TextEncoding = Encoding.ASCII
};

var serial = new SerialComm("COM3", settings, "扫码枪");

serial.DataReceived += (s, e) =>
{
    // 串口是字节流，这里只保证“本次读到的全部字节”，不保证是完整业务帧
    Console.WriteLine("收到 " + e.Data.Length + " 字节，来自 " + e.Remote);
};

serial.StateChanged += (s, state) => Console.WriteLine("状态：" + state);
serial.ErrorOccurred += (s, e) => Console.WriteLine("串口错误：" + e.Error.Message);

await serial.OpenAsync();

// 丢弃设备上电残留数据（建议打开后调用一次）
serial.DiscardBuffers();

await serial.SendAsync(Encoding.ASCII.GetBytes("AT\r\n"));

// 轮询模式：读取驱动缓冲区中当前全部可用字节
byte[] pending = serial.ReadAvailable();

await serial.CloseAsync();
```

**串口分包说明**：`SerialComm` 目前**不提供 `PacketReaderFactory`**，因此不会触发 `PacketsReceived`。
需要在串口上做帧解析时，可自行持有分包器并喂入 `DataReceived`：

```csharp
using System;
using System.Text;
using Jory.Communication;

var reader = new DelimiterPacketReader(Encoding.ASCII.GetBytes("\r\n"));

serial.DataReceived += (s, e) =>
{
    // 分包器实例只能由一个线程使用；串口事件本身是串行的，可直接调用
    var packets = reader.TryReadPackets(e.Data, 0, e.Data.Length);
    if (packets == null) return;

    foreach (byte[] frame in packets)
        Console.WriteLine("完整帧：" + Encoding.ASCII.GetString(frame));
};
```

> `ReadAvailable()` 读取的是驱动缓冲区；`SerialPort` 的 `DataReceived` 回调已经会把当时可用字节读空，
> 因此推荐事件驱动；`ReadAvailable` 更适合轮询式程序。两者混用时不要期望同一批数据被读到两次。

### 5. 分包器 IPacketReader

库内提供三种实现，均实现 [`IPacketReader`](Core/IPacketReader.cs)：实现方自行缓存半包，调用方无需保留接收缓冲区。

#### 5.1 分隔符 DelimiterPacketReader

```csharp
// 单字节分隔符：'\n'
var byLf = new DelimiterPacketReader((byte)'\n');

// 多字节分隔符："\r\n"，并保留分隔符
var byCrLf = new DelimiterPacketReader(
    new byte[] { (byte)'\r', (byte)'\n' },
    includeDelimiter: true,
    maxFrameSize: 64 * 1024);

client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');
```

- 默认剔除末尾分隔符；`includeDelimiter: true` 时保留。
- 相邻分隔符产生的空帧会被跳过。
- 缓存超过 `maxFrameSize` 时丢弃并重置，防止恶意/异常数据撑爆内存。
- `PendingBytes` 可查看当前缓存的半包长度。

#### 5.2 长度前缀 LengthPrefixPacketReader

```csharp
// 4 字节小端长度前缀，长度只表示负载（不含前缀）
var reader = new LengthPrefixPacketReader(
    prefixBytes: 4,
    littleEndian: true,
    lengthIncludesPrefix: false,
    maxFrameSize: 1024 * 1024);

server.PacketReaderFactory = () => new LengthPrefixPacketReader(2, littleEndian: false);
```

- `prefixBytes` 只能是 1、2、4。
- 返回的包**不包含**长度前缀，只包含负载。
- 长度字段非法（负数、小于前缀、超过上限）时清空缓存并抛 `InvalidDataException`。此时流已失步，应**重建连接**，不要继续解析。

#### 5.3 定长帧 FixedLengthPacketReader

```csharp
// 每 64 字节一帧
var fixedReader = new FixedLengthPacketReader(64);
server.PacketReaderFactory = () => new FixedLengthPacketReader(64);
```

#### 5.4 自定义分包器

实现 `IPacketReader` 即可。下面示例解析“2 字节大端负载长度 + 负载”：

```csharp
using System;
using System.Collections.Generic;
using Jory.Communication;

public sealed class UInt16LengthPacketReader : IPacketReader
{
    private readonly List<byte> _buffer = new List<byte>();

    public IList<byte[]> TryReadPackets(byte[] buffer, int offset, int count)
    {
        for (int i = 0; i < count; i++)
            _buffer.Add(buffer[offset + i]);

        List<byte[]> packets = null;

        while (_buffer.Count >= 2)
        {
            int length = (_buffer[0] << 8) | _buffer[1];
            if (_buffer.Count < 2 + length) break;

            byte[] payload = _buffer.GetRange(2, length).ToArray();
            _buffer.RemoveRange(0, 2 + length);

            if (packets == null) packets = new List<byte[]>();
            packets.Add(payload);
        }

        return packets;
    }

    public void Reset() => _buffer.Clear();
    public void Dispose() => _buffer.Clear();
}
```

约束：

- 实现**不要求线程安全**，同一实例只由一个接收循环使用。
- 返回 `null` 或空集合表示数据不足，调用方不会报错。
- 未构成完整包的数据由实现内部缓存；`Reset()` 在连接重建时调用。

### 6. 自动重连 ReconnectManager

`ReconnectManager` 持有 `IComm` 的所有权，监听其状态变化，在跌回 `Closed` 时按退避策略重建连接。

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;

var client = new TcpClientComm("127.0.0.1", 9000);
client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

var reconnect = new ReconnectManager(client)
{
    InitialDelay = 1000,        // 首次重连延迟（毫秒）
    MaxDelay = 30000,           // 延迟上限
    MaxAttempts = 0,            // 0 = 不限次数
    ReconnectDelay = 500        // 连接断开后、开始重连前的固定等待
};

reconnect.ConnectFailed += (s, e) =>
    Console.WriteLine("连接失败（第 " + reconnect.AttemptCount + " 次）：" + e.Error.Message);

reconnect.Connected += (s, manager) =>
    Console.WriteLine("连接成功：" + client.Name);

client.PacketsReceived += async (s, e) =>
{
    foreach (byte[] packet in e.Packets)
    {
        Console.WriteLine("收到：" + Encoding.UTF8.GetString(packet));

        try { await client.SendAsync(Encoding.UTF8.GetBytes("pong\n")); }
        catch (Exception ex) { Console.WriteLine("发送失败：" + ex.Message); }
    }
};

// 等待“首次连接”结果；若配置了有限尝试次数并全部失败，这里会抛异常
await reconnect.StartAsync();
Console.WriteLine("首次连接完成，可写：" + client.IsWritable);

// ... 业务运行 ...

reconnect.Dispose();      // 停止重连、退订事件并释放 client
```

退避规则：

- 第 n 次失败后等待 `InitialDelay * 2^(n-1)`，封顶 `MaxDelay`；
- 实际延迟再乘以 `0.5 ~ 1.0` 的随机抖动，避免大量客户端同时重连形成惊群；
- 连接成功后 `AttemptCount` 归零；
- 已建立连接断开后先等待 `ReconnectDelay` 再重建，防止“对端 accept 后立即关闭”造成热循环。

注意：

- `StartAsync()` 没有取消令牌；要停止请调用 `Stop()`（关闭连接但保留对象）或 `Dispose()`（释放连接对象）。
- `Dispose()` 会释放被管理的 `IComm`，不要再单独 `Dispose` 它。
- `ReconnectManager` 只应包裹支持重新 `OpenAsync` 的类型（如 `TcpClientComm`），不适合一次性生命周期对象。

### 7. 日志 Log / ILogger

默认日志输出到 `System.Diagnostics.Trace`，零配置可用。要在程序启动时接管日志：

```csharp
using System;
using Jory.Communication.Logging;

// 必须在创建任何通信对象之前设置
Log.Factory = new ConsoleLoggerFactory();

public sealed class ConsoleLoggerFactory : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => new ConsoleLogger(categoryName);
}

public sealed class ConsoleLogger : ILogger
{
    private readonly string _category;

    public ConsoleLogger(string category) { _category = category; }

    public bool IsEnabled(LogLevel level) => true;

    public void Log(LogLevel level, Exception exception, string message, params object[] args)
    {
        string text = args == null || args.Length == 0
            ? message
            : string.Format(message, args);

        Console.WriteLine("[{0}] {1} {2}{3}",
            level, _category, text,
            exception == null ? string.Empty : " | " + exception.Message);
    }
}
```

要点：

- 切换 `Log.Factory` 后**无需重启**：已缓存的分类日志器会在下次写日志时自动向新工厂重新解析。
- 赋 `null` 表示恢复默认 `Trace` 输出（**不会**关闭日志）。
- 要彻底关闭日志，注入一个返回 `NullLogger.Instance` 的工厂，或直接给分类返回 `NullLogger.Instance`。
- `ILogger` 实现必须线程安全；库会从多个收发线程调用。
- 日志实现内部抛出的异常会被吞掉，不影响通信流程。

库内使用完整类型名作为分类名，例如 `Jory.Communication.TcpClientComm`，便于按类型过滤。

### 8. 底层内核（高级）

门面类之下是 `Jory.Communication.Sockets` 中的内核，可单独使用，但需要自行管理生命周期与事件：

| 类型 | 说明 |
|------|------|
| `TcpServer` | SAEA 接受循环、会话表、共享缓冲区池 |
| `TcpSession` | 单会话收发、发送队列、背压、可选分包器 |
| `TcpClientConnection` | 单次 TCP 连接（含 DNS 解析、连接超时） |
| `TcpConnector` | 连接辅助 |
| `UdpEndpoint` | UDP 绑定、收发队列、组播 |
| `UdpPacket` | 数据报负载 + 来源端点 + 截断标记 |
| `SocketAsyncEventArgsPool` | `SocketAsyncEventArgs` 池 |
| `ByteArrayPool` / `SegmentBufferPool` | 字节数组 / 分段缓冲区池 |

```csharp
using Jory.Communication.Sockets;

var session = new TcpSession(socket);
session.MaxPendingSendBytes = 8 * 1024 * 1024;
session.DataReceived += (s, data) => { /* ... */ };
session.Start();
session.Send(payload);
session.Close();
session.Dispose();
```

> 除非需要绕过门面做特殊优化，否则建议使用 `TcpClientComm` / `TcpServerComm` / `UdpComm`，
> 它们已经处理好状态机、事件转发、异常上报与资源释放。

---

## API 速查

### 契约接口

| 接口 | 适用类型 | 关键成员 |
|------|----------|----------|
| `IComm` | 全部 | `Name`、`State`、`IsOpen`、`OpenAsync`、`CloseAsync`、`StateChanged`、`ErrorOccurred` |
| `IStreamConnection` | TCP 客户端、服务端会话、串口 | `SendAsync`、`DataReceived`、`PacketsReceived` |
| `IListener<TSession>` | TCP 服务端 | `SessionCount`、`Sessions`、`Broadcast`、`SessionAccepted` |
| `IDatagramChannel` | UDP | `SendToAsync`、`DatagramReceived` |

### TcpClientComm

| 成员 | 说明 |
|------|------|
| `TcpClientComm(string host, int port, string name = null)` | 主机名/IP + 端口 |
| `TcpClientComm(EndPoint endPoint, string name = null)` | 直接指定端点 |
| `ServerEndPoint` | 目标端点 |
| `Session` | 当前底层会话，未连接为 `null` |
| `IsConnected` / `IsWritable` / `PendingSendBytes` | 连接与发送状态 |
| `ConnectPayload` | 连接成功后立即发送的数据 |
| `ConnectTimeout` / `ReceiveBufferSize` | 打开前配置 |
| `PacketReaderFactory` | 分包器工厂，打开前设置 |
| `Tag` | 业务附加数据（同步到会话） |
| `BackpressureChanged` | 可写状态变化 |

### TcpServerComm / TcpSessionComm

| 成员 | 说明 |
|------|------|
| `TcpServerComm(IPEndPoint localEndPoint, string name = null)` | 监听端点，端口可传 0 |
| `LocalEndPoint` | 实际监听端点（端口 0 时打开后回填） |
| `SessionCount` / `Sessions` | 当前活动会话 |
| `Backlog` / `ReceiveBufferSize` / `NoDelay` / `ExclusiveAddressUse` | 打开前配置 |
| `PacketReaderFactory` | 每个连接的分包器工厂 |
| `SessionAccepted` / `AcceptFailed` | 接入 / 接受失败事件 |
| `Broadcast(byte[])` / `BroadcastAsync` | 广播，返回成功入队会话数 |
| `TcpSessionComm.SessionId` / `RemoteEndPoint` / `PacketReader` | 会话信息 |
| `TcpSessionComm.IsWritable` / `PendingSendBytes` | 会话发送状态 |
| `TcpSessionComm.Session` | 底层 `TcpSession`（`Tag`、`MaxPendingSendBytes` 等） |

### UdpComm

| 成员 | 说明 |
|------|------|
| `UdpComm(int localPort, IPEndPoint defaultRemote = null, string name = null)` | 按端口绑定 |
| `UdpComm(IPEndPoint localEndPoint, IPEndPoint defaultRemote = null, string name = null)` | 按端点绑定 |
| `LocalEndPoint` / `RemoteEndPoint` | 本地 / 固定远端 |
| `ReceiveBufferSize` / `EnableBroadcast` / `ReuseAddress` / `MaxPendingSendCount` | 打开前配置 |
| `PendingSendCount` | 发送积压观测 |
| `SendAsync` | 发给固定远端 |
| `SendToAsync` | 发给指定远端 |
| `ReplyAsync(UdpPacket)` | 回发到数据报来源 |
| `JoinMulticastGroup` / `LeaveMulticastGroup` | 组播加入 / 退出 |

### SerialComm

| 成员 | 说明 |
|------|------|
| `SerialComm(string portName, SerialPortSettings settings = null, string name = null)` | 端口名 + 参数 |
| `PortName` / `Settings` | 当前配置 |
| `DiscardBuffers()` | 清空驱动收发缓冲 |
| `ReadAvailable()` | 读取当前可用字节 |
| `DataReceived` | 原始字节事件（串口不分包） |

`SerialPortSettings` 主要参数：`BaudRate`（默认 115200）、`DataBits`（8）、`Parity`、`StopBits`、`Handshake`、`DtrEnable`、`RtsEnable`、`ReadBufferSize`、`WriteBufferSize`、`ReadTimeout`、`WriteTimeout`、`TextEncoding`。

### ReconnectManager

| 成员 | 说明 |
|------|------|
| `ReconnectManager(IComm comm)` | 接管连接所有权 |
| `InitialDelay` / `MaxDelay` / `MaxAttempts` / `ReconnectDelay` | 退避参数 |
| `IsRunning` / `AttemptCount` | 运行状态 |
| `StartAsync()` | 启动并等待首次连接 |
| `Stop()` / `Dispose()` | 停止重连 / 释放连接 |
| `Connected` / `ConnectFailed` | 连接结果事件 |

---

## 完整示例：行协议 Echo 客户端/服务端

### 服务端（Server.exe）

```csharp
using System;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;

internal static class ServerProgram
{
    private static async Task Main()
    {
        var server = new TcpServerComm(new IPEndPoint(IPAddress.Any, 9000));
        server.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

        server.ErrorOccurred += (s, e) => Log("服务端错误", e.Error);

        server.SessionAccepted += (s, session) =>
        {
            Log("接入", session.RemoteEndPoint);

            session.PacketsReceived += async (sender, e) =>
            {
                foreach (byte[] packet in e.Packets)
                {
                    string line = Encoding.UTF8.GetString(packet);
                    Log("收到", line);

                    try
                    {
                        byte[] reply = Encoding.UTF8.GetBytes(line.ToUpperInvariant() + "\n");
                        await session.SendAsync(reply);
                    }
                    catch (Exception ex)
                    {
                        Log("发送失败", ex);
                    }
                }
            };

            session.StateChanged += (sender, state) =>
            {
                if (state == CommState.Closed) Log("断开", session.RemoteEndPoint);
            };

            session.ErrorOccurred += (sender, e) => Log("会话错误", e.Error);
        };

        await server.OpenAsync();
        Log("监听", server.LocalEndPoint);
        Console.ReadLine();
        await server.CloseAsync();
        server.Dispose();
    }

    private static void Log(string tag, object value)
    {
        Console.WriteLine("[{0:HH:mm:ss}] {1}: {2}", DateTime.Now, tag, value);
    }
}
```

### 客户端（Client.exe）

```csharp
using System;
using System.Text;
using System.Threading.Tasks;
using Jory.Communication;

internal static class ClientProgram
{
    private static async Task Main()
    {
        var client = new TcpClientComm("127.0.0.1", 9000);
        client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

        var reconnect = new ReconnectManager(client)
        {
            InitialDelay = 500,
            MaxDelay = 10000,
            ReconnectDelay = 300
        };

        client.PacketsReceived += (s, e) =>
        {
            foreach (byte[] packet in e.Packets)
                Console.WriteLine("<- " + Encoding.UTF8.GetString(packet));
        };

        client.ErrorOccurred += (s, e) => Console.WriteLine("错误：" + e.Error.Message);
        reconnect.ConnectFailed += (s, e) =>
            Console.WriteLine("重连中（第 " + reconnect.AttemptCount + " 次）：" + e.Error.Message);

        await reconnect.StartAsync();
        Console.WriteLine("已连接，输入内容发送，exit 退出");

        string line;
        while ((line = Console.ReadLine()) != null && line != "exit")
        {
            try
            {
                await client.SendAsync(Encoding.UTF8.GetBytes(line + "\n"));
            }
            catch (Exception ex)
            {
                Console.WriteLine("发送失败：" + ex.Message);
            }
        }

        reconnect.Dispose();
    }
}
```

运行效果：

```
[12:00:01] 监听: 0.0.0.0:9000
[12:00:05] 接入: 127.0.0.1:53142
[12:00:08] 收到: hello
客户端 <- HELLO
```

---

## 常见问题与注意事项

1. **事件回调里不要阻塞。** 接收事件在 IO 线程触发，长时间阻塞会拖慢甚至卡死接收循环。耗时处理请投递到线程池或专用队列。
2. **UI 线程必须自行切回。** 库不切换同步上下文；WPF/WinForms 请使用 `Dispatcher` / `Control.Invoke`。
3. **`SendAsync` 完成 != 对端收到。** 它只代表数据已入队；真实写入失败通过 `ErrorOccurred` / `StateChanged` 上报。
4. **TCP 必须处理粘包。** 不要假设一次 `DataReceived` 等于一条业务消息；使用分包器或自行组帧。
5. **配置项只在打开前生效。** `PacketReaderFactory`、`ReceiveBufferSize`、`Backpressure` 相关上限等应在 `OpenAsync` 之前设置。
6. **服务端必须订阅 `SessionAccepted`。** 否则新连接会被立即关闭。
7. **UDP 的 `IsOpen` 不代表对端可达。** 它只表示本地端口已经绑定。
8. **UDP 单个数据报超过 `ReceiveBufferSize` 会被截断。** 请按最大报文设置缓冲（默认 8192）。
9. **长度前缀分包失步后不要继续解析。** 收到 `InvalidDataException` 应重建连接，并调用 `Reset()` 清理半包。
10. **`ReconnectManager` 拥有连接对象。** 不要重复 `Dispose` 被管理的 `IComm`；停止重连用 `Stop()`。
11. **串口暂不分包。** `SerialComm` 不触发 `PacketsReceived`，需要自行用 `IPacketReader` 处理。
12. **日志工厂要在创建通信对象前设置。** 运行中切换也可以，但启动时设置最直观。
13. **`Dispose` 会同步等待关闭。** 在 UI 线程释放大连接时可能短暂卡顿，建议在后台线程完成释放。

---

## 项目结构

```
Jory.Communication/
├── Core/
│   ├── Contracts.cs                  # IComm / IStreamConnection / IListener / IDatagramChannel
│   ├── ConnectionBase.cs             # 状态机、生命周期、错误事件
│   ├── StreamConnectionBase.cs       # 流式连接公共实现（SendAsync / DataReceived / PacketsReceived）
│   ├── IPacketReader.cs              # 分包器契约
│   ├── DelimiterPacketReader.cs      # 分隔符分包
│   ├── LengthPrefixPacketReader.cs   # 长度前缀分包
│   ├── FixedLengthPacketReader.cs    # 定长帧分包
│   └── FrameBuffer.cs                # 内部分包缓存
├── Comm/
│   ├── TcpClientComm.cs              # TCP 客户端门面
│   ├── TcpServerComm.cs              # TCP 服务端门面
│   ├── TcpSessionComm.cs             # 服务端会话视图
│   ├── UdpComm.cs                    # UDP 门面
│   ├── SerialComm.cs                 # 串口门面
│   └── ReconnectManager.cs           # 重连管理器
├── Serial/
│   ├── SerialPortSettings.cs         # 串口参数
│   └── SerialPortTransport.cs        # 串口内核
├── Sockets/
│   ├── TcpServer.cs / TcpSession.cs
│   ├── TcpClientConnection.cs / TcpConnector.cs
│   ├── UdpEndpoint.cs / UdpPacket.cs
│   ├── SocketAsyncEventArgsPool.cs
│   ├── SocketExtensions.cs
│   └── ISocketOperationOwner.cs
├── Buffers/
│   ├── ByteArrayPool.cs
│   └── SegmentBufferPool.cs
├── Logging/
│   ├── Log.cs / ILogger.cs / LoggerExtensions.cs / LogLevel.cs
└── Properties/AssemblyInfo.cs
```

---

## 构建

使用 Visual Studio 打开解决方案（或直接打开 `Jory.Communication.csproj`），选择 `Debug` / `Release` 生成即可，产物为 `Jory.Communication.dll`。

命令行（Git Bash 下注意 MSBuild 开关语法）：

```bash
# 本机 Visual Studio 2022 Professional 的 MSBuild
"/c/Program Files/Microsoft Visual Studio/2022/Professional/MSBuild/Current/Bin/MSBuild.exe" \
    Jory.Communication.csproj -t:Rebuild -p:Configuration=Release
```

> 工程为旧式 `.csproj`，使用 MSBuild 15.0 工具集；请使用 `-t:` / `-p:` 形式的开关。

---

## 许可证

本仓库尚未指定许可证。如需开源分发，请先添加 `LICENSE` 文件（例如 MIT）。
