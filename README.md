# Jory.Toolkit

面向 **.NET Framework 桌面与上位机开发** 的个人 C# 工具集，由两个相互独立的类库组成：

| 库 | 程序集 | 目标框架 | 内容 |
|----|--------|----------|------|
| **Jory.Common** | `Jory.Common.dll` | .NET Framework 4.5 | 依赖注入容器、日志封装、IO/INI/XML、字节序转换、MVVM 基类、WPF 转换器、字符串/字节工具 |
| **Jory.Communication** | `Jory.Communication.dll` | .NET Framework 4.6.2 | TCP 客户端/服务端、UDP、串口的统一通信抽象，含分包器、自动重连、缓冲池 |

两个库按需引用、互不依赖（Demo 同时用到两者）。适用于 WPF / WinForms / 控制台程序，尤其适合工业上位机、设备监控类软件的基础层。

> **建议先读 `Jory.IOC`**：它是整个工具集的装配底座，决定对象如何创建、依赖如何传递、生命周期由谁管理。`Jory.ToolkitDemo` 的五个通信面板全部由容器组装；即使不使用其它模块，也可以只引入 `Jory.Common.dll` 获得一个零第三方依赖的 DI 容器。

> 仓库地址：https://github.com/JoryJang/Jory.Toolkit

---

## 目录

- [环境要求](#环境要求)
- [获取与引用](#获取与引用)
- [解决方案结构](#解决方案结构)
- [命名空间速查](#命名空间速查)
- [Jory.Common 模块](#jorycommon-模块)
  - [IOC 依赖注入容器](#1-ioc-依赖注入容器joryioc)
    - [它解决什么问题](#11-它解决什么问题)
    - [设计思路](#12-设计思路)
    - [使用场景](#13-使用场景)
    - [快速上手](#14-快速上手)
    - [进阶用法](#15-进阶用法)
    - [生命周期与释放](#16-生命周期与释放)
    - [能力边界](#17-能力边界)
  - [日志封装 NLogger](#2-日志封装-nloggerjorylog)
  - [文件与目录 / INI / XML](#3-文件与目录--ini--xml)
  - [字节与大小端转换](#4-字节与大小端转换-endianconverter)
  - [MVVM 基类](#5-mvvm-基类-viewmodelbase--propertychangedmodel)
  - [WPF 值转换器](#6-wpf-值转换器)
  - [枚举扩展与通用函数](#7-枚举扩展与通用函数)
  - [诊断小工具](#8-诊断小工具)
- [Jory.Communication 概览](#jorycommunication-概览)
- [示例程序 Jory.ToolkitDemo](#示例程序-jorytoolkitdemo)
- [测试](#测试)
- [构建](#构建)
- [许可证](#许可证)

---

## 环境要求

| 依赖 | 说明 |
|------|------|
| .NET Framework 4.5+ | `Jory.Common`（WPF 转换器需要 `PresentationCore` / `PresentationFramework` / `WindowsBase`） |
| .NET Framework 4.6.2+ | `Jory.Communication` |
| Visual Studio 2019+ | 旧式 `.csproj`（MSBuild 15.0），解决方案为 `.slnx` 格式，需较新 VS 打开 |
| NLog 6.1.4 | 已随仓库内置于 `packages/`，无需 NuGet 还原 |

---

## 获取与引用

```bash
git clone https://github.com/JoryJang/Jory.Toolkit.git
```

引用方式（二选一）：

1. **引用工程**：把 `Jory.Common/Jory.Common.csproj`（和/或 `Jory.Communication/Jory.Communication.csproj`）添加到你的解决方案，然后"添加引用 → 项目"。
2. **引用编译产物**：复制 `Jory.Common.dll`（及其依赖 `packages/NLog.6.1.4/lib/net45/NLog.dll`）或 `Jory.Communication.dll` 到你的输出目录。

---

## 解决方案结构

```
Jory.Toolkit/
├── Jory.Toolkit.slnx          # 解决方案
├── Jory.Common/               # 通用工具库
│   ├── Jory.Common.csproj
│   ├── IOC/                   # 依赖注入容器（Jory.IOC）
│   ├── NLog/                  # NLog 封装（Jory.Log）+ 内置 NLog.config
│   ├── Converter/             # WPF 值转换器
│   ├── IO/                    # 文件/目录/INI/XML
│   ├── MVVM/                  # 通知属性基类
│   ├── Binary/                # 大小端字节转换
│   ├── Extensions/            # 枚举扩展
│   ├── Diagnostics/           # MiniDump / 计时
│   ├── System/                # 控制台窗口显隐
│   └── Utility/               # Functions 通用函数集
├── Jory.Communication/        # 通信库（独立工程，详见其 README）
│   └── Jory.Communication.csproj
├── Jory.ToolkitDemo/          # WPF 演示程序（TCP/UDP/串口五个面板）
├── Tests/                     # Functions / IOC / Communication 三套测试
├── packages/                  # NuGet 包（NLog）
└── Docs/                      # 开发过程文档
```

---

## 命名空间速查

| 命名空间 | 内容 |
|----------|------|
| `Jory.Common` | IO、INI/XML、字节转换、MVVM 基类、WPF 转换器、枚举扩展、Functions |
| `Jory.IOC` | 依赖注入容器（`Container`、`DependencyInjectAttribute` 等） |
| `Jory.Log` | `NLogger` 日志封装 |
| `Jory.Communication` | 通信门面（`TcpClientComm` / `TcpServerComm` / `UdpComm` / `SerialComm` 等） |
| `Jory.Communication.Logging` | 通信库日志门面（`Log.Factory` 可接入任意日志框架） |

---

## Jory.Common 模块

### 1. IOC 依赖注入容器（`Jory.IOC`）

> **定位**：工具集的装配底座。它不提供业务能力，但决定对象**如何创建、依赖如何传递、生命周期由谁管理**。

`Jory.IOC` 是一个零第三方依赖、特性驱动的轻量容器，目标框架 .NET Framework 4.5（C# 7.3 可用）。核心能力包括 Singleton / Transient 两种生命周期、构造函数 / 属性 / 方法三级注入、命名 Key 多实现、开放泛型、自定义工厂、`IServiceProvider` 兼容、循环依赖检测与 `IDisposable` 统一释放。

#### 1.1 它解决什么问题

| 痛点 | 传统写法 | 使用容器后 |
|------|----------|-----------|
| 类与实现强耦合 | 在调用点直接 `new FileLog()`，换实现要改所有调用点 | 注册"接口 → 实现"，调用方只依赖接口 |
| 依赖层层传递 | `new A(new B(new C(new D())))`，构造函数参数不断膨胀 | 容器递归解析构造函数参数，自动补齐整条依赖链 |
| 生命周期散落 | 单例靠静态字段或全局变量，多线程下重复创建 | 生命周期集中声明，Singleton 由双重检查锁保证唯一 |
| 同接口多实现 | 用 `switch` / 枚举在调用点选择实现 | 命名 Key 注册，按配置或运行时参数取用 |
| 单元测试困难 | 依赖真实设备、文件、数据库 | 注册测试替身即可替换，无需改业务代码 |

没有容器时，依赖关系在调用点被同时固化：

```csharp
var service = new AlarmService(new FileLog(), new TcpTransport("192.168.1.10", 5025));
```

这一行绑定了三件事：`AlarmService` 的构造方式、日志实现、传输实现。任何一项要换（文件日志换数据库、TCP 换串口、真实仪器换模拟器），都要回到每个 `new` 的位置修改。

引入容器后，调用方只声明"我需要什么"，实现在组合根统一决定：

```csharp
container.RegisterSingleton<ILog, FileLog>();
container.RegisterSingleton<ITransport>(r => new TcpTransport("192.168.1.10", 5025));
container.RegisterTransient<AlarmService>();

var service = container.Resolve<AlarmService>();   // 两个依赖由容器递归注入
```

它的价值可以归纳为四点：

1. **解耦**：业务类只认接口，不认具体类型，也不关心依赖从哪里来。
2. **集中**：所有对象装配与生命周期决策集中在启动时的一处，排障时不必全工程搜索 `new`。
3. **可替换**：换实现只改注册行；同一套业务代码可跑真实设备、模拟器、回放数据。
4. **可测试**：测试中注册 Fake 实现，即可脱离硬件与外部环境验证业务逻辑。

#### 1.2 设计思路

容器由四个职责明确的部分组成，而不是一个"什么都做"的反射工厂：

| 组成 | 位置 | 职责 |
|------|------|------|
| 接口分层 | `IRegistered` → `IRegistrator` / `IResolver` → `IContainer` | 按"查询 / 注册 / 解析"拆分契约，调用方只依赖需要的最小接口 |
| 注册描述符 | `DependencyDescriptor` | 承载一条注册的全部元信息：服务类型、实现类型或实例、生命周期、工厂、解析回调 |
| 容器内核 | `Container` | 注册表、解析、实例创建、三级注入、循环检测、释放跟踪 |
| 易用层 | `ContainerExtension` | 泛型 + 链式扩展方法，覆盖注册、解析、尝试解析、反注册、显式释放 |

四个关键设计决策：

**1）接口隔离，而不是暴露一个万能类。** `IRegistrator` 只负责写注册表，`IResolver` 只负责解析并继承 `IServiceProvider`，`IContainer` 才把两者合并。业务代码可以只接收 `IResolver`，从而在编译期就无法误调用注册方法；需要接入第三方框架时，`Container` 又能直接作为 `IServiceProvider` 使用。

**2）描述符驱动，注册表保持简单。** 注册表是 `ConcurrentDictionary<string, DependencyDescriptor>`，键由"服务类型全名 + 命名 Key"组成，因此同一类型的不同 Key 互不覆盖。解析闭合泛型时，先回退到开放泛型定义（如 `IRepository<>`）查找，再用请求的类型参数还原实现类型；这也是 `IRepository<User>` 无需逐个注册的原因。

**3）约定优先，特性补充。** 构造函数注入默认生效：优先选带 `[DependencyInject]` 的构造函数，否则选参数最多的公共构造函数。属性与方法注入必须显式标记 `[DependencyInject]`，避免容器"猜"哪些成员需要赋值；类上的 `[DependencyType]` 可进一步限定只做哪些注入，跳过无关反射。每个类型的注入元数据（构造函数、待注入属性/方法）只反射一次并缓存，后续解析直接复用。

**4）把运行时风险前置。** 单例创建使用双重检查锁；解析入口维护线程独立的解析栈，检测到环时抛出含完整类型链的异常（`A -> B -> A`），而不是栈溢出；容器释放后继续注册或解析会抛 `ObjectDisposedException`；可释放实例按生命周期策略登记，避免"创建了却没人 Dispose"。

一次解析的完整路径：

```text
Register(...)  ──►  描述符表：服务类型 + Key → DependencyDescriptor
                          │
Resolve<T>()  ──►  循环检测（当前线程解析栈）
                          │
                   命中描述符？── 否 ──► 基础类型/string 返回 null；其它抛"尚未注册"
                          │ 是
              Singleton？── 是 ──► 缓存命中则直接返回；否则加锁创建并缓存
                          │ 否
              反射缓存 → 选择构造函数 → 递归解析参数
                          │
              属性注入 → 方法注入 → OnResolved 回调 → 按策略登记释放
```

#### 1.3 使用场景

| 场景 | 落地方式 |
|------|----------|
| **WPF / WinForms 组合根** | `App.OnStartup` 创建容器、注册服务与 ViewModel，窗口只负责把 `DataContext` 设为解析结果；窗体代码不再 `new` 业务对象 |
| **上位机设备与协议替换** | 定义 `IInstrument` / `ITransport`，真实仪器、模拟器、回放源分别实现；切换只改注册，业务与界面零改动 |
| **同接口多实现** | 日志按目的地分为 `console` / `file` / `database`，用命名 Key 注册，按配置选择 |
| **单元测试** | 注册 `FakeLog`、`FakeTransport` 替代真实依赖，测试无需连接设备或网络 |
| **共享资源与短生命周期对象** | 串口、连接池、配置缓存注册为 Singleton；一次任务、一个报文解析器注册为 Transient |
| **泛型仓储 / 处理器** | 注册开放泛型 `IRepository<>`，按实体类型直接解析，避免为每个实体重复注册 |
| **旧项目渐进接入** | 已有窗体或 ViewModel 不必先注册，用 `ResolveWithoutRoot` 创建根对象，其成员依赖仍由容器注入 |

容器最典型的使用方式不是"到处 `Resolve`"，而是**只在组合根解析一次**。组合根也是全工程唯一需要认识具体类型的地方：

```csharp
// 真实仪器与模拟器共用同一套业务代码，切换只改注册
container.RegisterSingleton<ILog, FileLog>();
container.RegisterSingleton<IInstrument, DpoScope>();
// container.RegisterSingleton<IInstrument, SimulatedScope>();
container.RegisterTransient<MainViewModel>();
```

业务类通过构造函数接收依赖，而不是主动向容器索取。把容器当全局变量在业务代码里 `Resolve`，等于把编译期依赖换成了运行期字符串/类型查找，反而降低可读性与可测性——这是 Service Locator 反模式，应当避免。

#### 1.4 快速上手

**第 1 步：定义服务契约与实现。** 实现类的构造函数声明它需要什么，不需要任何特性：

```csharp
using Jory.IOC;

public interface ILog { void Write(string message); }

public sealed class FileLog : ILog
{
    public void Write(string message) { /* 写文件 */ }
}

public interface IInstrument
{
    string Id { get; }
    void Connect();
}

public sealed class DpoScope : IInstrument
{
    private readonly ILog _log;

    public DpoScope(ILog log) { _log = log; }   // 构造函数注入，无需标记

    public string Id { get { return "DPO"; } }

    public void Connect() { _log.Write("DPO connected"); }
}

public sealed class MainViewModel
{
    private readonly IInstrument _instrument;

    public MainViewModel(IInstrument instrument) { _instrument = instrument; }
}
```

**第 2 步：注册并解析。** 注册顺序不影响解析，容器会按构造函数参数类型递归查找：

```csharp
var container = new Container();

container.RegisterSingleton<ILog, FileLog>();
container.RegisterSingleton<IInstrument, DpoScope>();
container.RegisterTransient<MainViewModel>();

var vm = container.Resolve<MainViewModel>();   // FileLog 与 DpoScope 自动创建并注入
```

**第 3 步：在 WPF 启动与退出点接上生命周期。** 退出时释放容器，容器会回收其创建并跟踪的可释放实例：

```csharp
private Container _container;

protected override void OnStartup(StartupEventArgs e)
{
    base.OnStartup(e);

    _container = new Container();
    _container.RegisterSingleton<ILog, FileLog>();
    _container.RegisterSingleton<IInstrument, DpoScope>();
    _container.RegisterTransient<MainViewModel>();

    var window = new MainWindow { DataContext = _container.Resolve<MainViewModel>() };
    window.Show();
}

protected override void OnExit(ExitEventArgs e)
{
    _container.Dispose();
    base.OnExit(e);
}
```

#### 1.5 进阶用法

**命名 Key：同一接口的多个实现**

```csharp
container.RegisterSingleton<ILog, ConsoleLog>("console");
container.RegisterSingleton<ILog, FileLog>("file");
container.RegisterSingleton<ILog, DatabaseLog>("database");

var fileLog = container.Resolve<ILog>("file");

// 也可以在成员上指定 Key，让容器注入特定实现
public sealed class AuditService
{
    [DependencyInject("database")] public ILog AuditLog { get; set; }
}

container.RegisterTransient<AuditService>();
var audit = container.Resolve<AuditService>();   // AuditLog 已注入 database 实现
```

**开放泛型：一次注册，按需闭合**

```csharp
public interface IRepository<T> { }
public sealed class Repository<T> : IRepository<T> { }

container.RegisterTransient(typeof(IRepository<>), typeof(Repository<>));

var deviceRepo = container.Resolve<IRepository<Device>>();   // 自动构造 Repository<Device>
```

**自定义工厂与外部实例**

```csharp
// 工厂：实例化逻辑复杂（读配置、建连接、选择实现）时使用
container.RegisterSingleton<ILog>(r => new FileLog());

// 外部已有实例：直接托管为单例，生命周期仍由调用方负责
container.RegisterSingleton<ILog>(existingLog);
```

**属性注入、方法注入与注入范围限定**

```csharp
[DependencyType(DependencyType.Constructor | DependencyType.Property)]
public sealed class AlarmService
{
    public AlarmService(ILog log) { }                        // 构造注入

    [DependencyInject] public ITransport Transport { get; set; }   // 属性注入

    [DependencyInject]
    public void Init(ILog log) { }                           // 方法注入（本例被 DependencyType 排除）
}

container.RegisterTransient<AlarmService>();
var alarm = container.Resolve<AlarmService>();   // Transport 已注入，Init 不会执行
```

`[DependencyType]` 是位标志：`Constructor = 1`、`Property = 2`、`Method = 4`。省略该特性时三种注入都会执行；显式限定时只执行指定位，可减少不必要的反射扫描。

**未注册的根类型与可选依赖**

```csharp
// 根类型自身未注册，但其构造函数/属性/方法的依赖已在容器中
var vm = container.ResolveWithoutRoot<LegacyFormViewModel>();

// 未注册返回 null，不抛异常；适合可选扩展点
var audit = container.TryResolve<IAuditService>();
```

**作为 `IServiceProvider` 接入第三方框架**

```csharp
IServiceProvider provider = container;                       // Container 实现 IServiceProvider
var log = (ILog)provider.GetService(typeof(ILog));           // 未注册返回 null
```

#### 1.6 生命周期与释放

| 注册方式 | 实例来源 | 每次解析的结果 | 容器是否负责释放 |
|----------|----------|----------------|------------------|
| `RegisterSingleton<TFrom, TTo>()` | 容器反射创建，首次缓存 | 同一实例 | 是 |
| `RegisterSingleton(instance)` | 外部已有实例 | 同一实例 | 否，由调用方管理 |
| `RegisterSingleton<T>(Func<IResolver, object>)` | 工厂，仅调用一次并缓存 | 同一实例 | 否，工厂产物当前不登记释放 |
| `RegisterTransient<TFrom, TTo>()` | 每次新建 | 新实例 | 默认否；`new Container(true)` 时登记 |

使用规则：

- 默认 `new Container()` 只跟踪由容器通过类型创建的单例；瞬态实例、工厂产物与外部传入实例均不在跟踪范围，用完由调用方释放或交给 GC。
- `container.Release(instance)` 只对**已被容器跟踪**的实例生效；默认配置下的瞬态不在跟踪范围，调用它是空操作。
- `container.Dispose()` 释放所有仍被跟踪的 `IDisposable` 实例，并将容器置为已释放状态；之后再注册或解析会抛 `ObjectDisposedException`。
- 通过 `RegisterSingleton(instance)` 传入的实例不会被容器释放，避免容器误释放调用方仍要使用的对象。

#### 1.7 能力边界

| 限制 | 说明与替代方案 |
|------|----------------|
| 不支持 Scoped 生命周期 | 仅 Singleton / Transient；需要"每请求/每会话"隔离时，用工厂为每次任务创建独立对象图 |
| 不支持 `Resolve<IEnumerable<T>>()` | 注册表为单值映射，同类型同 Key 会覆盖；多实现请用命名 Key 显式选择 |
| 不提供程序集批量扫描 | 需显式注册；这样启动路径可读、可审计，避免"魔法注册" |
| 基础类型不做注入 | `int` / `double` / `bool` / `string` 参数取默认值或 `null`；配置值建议封装为 Options 类后注册 |
| 解析期循环依赖直接报错 | 抛出含完整类型链的异常；应通过属性注入、工厂或重新划分职责打破环，而不是延迟到运行期栈溢出 |
| 属性/方法注入顺序不保证 | 构造函数之后执行；同类成员按反射返回顺序，不应依赖特定先后 |

三条设计建议：

1. **优先构造函数注入**：依赖关系显式、对象创建后即处于可用状态；属性/方法注入留给框架回调或可选依赖。
2. **Singleton 不要持有 Transient**：否则瞬态被单例长期捕获，生命周期失效（captive dependency）。需要时注入 `Func<T>` 或 `IResolver`，在用时再取。
3. **组合根保持唯一**：容器只在启动处组装对象图；业务代码通过构造函数接收依赖，不把容器当服务定位器使用。

> 完整 API 说明见 [`Jory.Common/IOC/README.md`](Jory.Common/IOC/README.md)，实现层面的深度解读见 [`Jory.Common/IOC/IOC代码解读.md`](Jory.Common/IOC/IOC代码解读.md)。

### 2. 日志封装 NLogger（`Jory.Log`）

NLog 的极简封装：启动时 `Init()` 一次，退出前 `ShutDown()` 刷新。程序目录存在 `NLog.config` 时自动采用；否则内置"控制台 + 按级别分文件的异步日志"（输出到 `Logs/`）。

```csharp
using Jory.Log;

NLogger.Init();                        // 可选 fileName 指定日志文件名前缀
NLogger.WriteInfo("程序启动");
NLogger.WriteWarn("警告");
NLogger.WriteError("出错了", ex);      // Exception 可空
NLogger.ShutDown();
```

### 3. 文件与目录 / INI / XML

```csharp
using Jory.Common;

// 目录与文件
if (!DirectoryHelper.IsExistDirectory(@"D:\data")) DirectoryHelper.CreateDir(@"D:\data");
DirectoryHelper.WriteText(@"D:\data\a.txt", "hello", Encoding.UTF8);
string[] files = DirectoryHelper.GetFileNames(@"D:\data", "*.txt", isSearchChild: true);

// INI（基于 Win32 API，支持分区、类型化读写）
var ini = new INIFile(@"D:\config.ini");
ini.WriteInt("Server", "Port", 8080);
int port = ini.ReadInt("Server", "Port", 80);
string[] sections = ini.GetSectionNames();

// XML（基于 XPath）
var xml = new XmlHelper(@"D:\data.xml");
string val = xml.GetValue("/root/name");
xml.Save();
```

### 4. 字节与大小端转换 EndianConverter

基元类型与字节数组在大端/小端间互转，内置 `BigEndian` / `LittleEndian` / `Default` 三个静态实例，自动判断与本机字节序是否一致。

```csharp
var conv = EndianConverter.BigEndian;
byte[] bytes = conv.GetBytes(0x1234);          // ushort -> 大端字节
ushort v = conv.ToUInt16(bytes, 0);
EndianConverter.DefaultEndianType = EndianType.Big;   // 切换默认端
```

### 5. MVVM 基类 ViewModelBase / PropertyChangedModel

```csharp
public class MainViewModel : ViewModelBase
{
    private string _name;
    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }   // [CallerMemberName] 自动取属性名
    }
}

public class Setting : PropertyChangedModel
{
    private int _count;
    public int Count
    {
        get => _count;
        set => SetProperty(ref _count, value);        // 仅在值变化时通知
    }
}
```

### 6. WPF 值转换器

七个即插即用的转换器，均可在 XAML 中声明为静态资源：

| 转换器 | 用途 |
|--------|------|
| `InverseConverter` | bool 取反 / Visibility 切换 / 数值取相反数（双向安全） |
| `BooleanToVisibilityConverter` | `bool → Visibility`，支持 `Hidden`、`Inverse` 参数 |
| `NullToVisibilityConverter` | `null → Collapsed` |
| `StringNullOrEmptyToVisibilityConverter` | 空串 → `Collapsed` |
| `EnumToBooleanConverter` | 枚举 ↔ bool（RadioButton 双向绑定常用） |
| `EqualityConverter` | 绑定值与参数相等 → bool / Visibility |
| `MultiBooleanConverter` | 多值 bool 组合（`Any` / `All`） |

```xml
<Window.Resources>
    <local:BooleanToVisibilityConverter x:Key="BoolToVisible"/>
    <local:EnumToBooleanConverter      x:Key="EnumToBool"/>
</Window.Resources>

<RadioButton Content="模式A"
             IsChecked="{Binding Mode, Converter={StaticResource EnumToBool}, ConverterParameter=A}"/>
```

### 7. 枚举扩展与通用函数

```csharp
using Jory.Common;

// 枚举（支持 [Description] 特性）
string desc = EnumExtensions.GetDescription(Color.Red);       // "红色"
Dictionary<int, string> dict = EnumExtensions.GetDictionary(typeof(Color));

// 校验
Functions.IsIPv4Address("192.168.1.1");
Functions.IsMacAddress("00-1B-2C-3D-4E-5F");
Functions.IsHexSequence("1A2F");

// 十六进制 / 字节
byte[] buf = Functions.HexToBytes("1A2F");
string hex = buf.ToHexString();                    // 扩展方法
short s = buf.ReadBigEndianInt16(0);
byte[] b32 = 0x12345678.ToBigEndianBytes();

// UI 线程（WPF 可用）
Functions.InvokeOnUiThread(() => textBox.Text = "更新");
```

### 8. 诊断小工具

```csharp
long ms = StopwatchHelper.Execute(() => { /* 被测代码 */ });   // 计量耗时

DumpHelper.Write("crash.dmp", DumpType.MiniDumpNormal);        // 进程 MiniDump

ConsoleManager.Show();   // 控制台窗口显隐（WPF 附带控制台调试用）
ConsoleManager.Hide();
```

---

## Jory.Communication 概览

统一封装 **TCP 客户端 / TCP 服务端 / UDP / 串口** 四种通信方式，核心设计：

- **生命周期状态机**：`Closed → Opening → Open → Faulted`，所有通信类型共享一致的 `OpenAsync` / `CloseAsync` / `Dispose` 语义与事件模型
- **可插拔分包器**：`DelimiterPacketReader` / `LengthPrefixPacketReader` / `FixedLengthPacketReader`，自动处理 TCP 粘包拆包
- **职责分离**：连接对象不重连、不分包——重连交给 `ReconnectManager`（指数退避 + 随机抖动），分包交给 `IPacketReader`
- **高性能内核**：基于 `SocketAsyncEventArgs`，带缓冲区池与发送背压控制
- **可替换日志**：`Jory.Communication.Logging.Log.Factory` 可接入 NLog / log4net / MEL 等

```csharp
using Jory.Communication;

// TCP 客户端 + 长度前缀分包 + 自动重连
var client = new TcpClientComm("127.0.0.1", 9000,
    new LengthPrefixPacketReader(4, bigEndian: true, lengthIncludesHeader: false));
client.DataReceived += (s, e) => Console.WriteLine($"收到 {e.Payload.Length} 字节");
await client.OpenAsync();

var reconnector = new ReconnectManager(client, maxAttempts: 10);
reconnector.Start();
```

> **完整文档见 [`Jory.Communication/README.md`](Jory.Communication/README.md)**：四种通信类型逐个讲解、分包器自定义、发送语义（入队而非送达）、线程模型、API 速查与完整的行协议 Echo 示例。

---

## 示例程序 Jory.ToolkitDemo

WPF 演示程序，五个面板覆盖通信库全部能力，可直接作为上位机界面的参考实现：

| 面板 | 演示内容 |
|------|----------|
| TCP 客户端 | 连接、分包模式、发送 HEX/文本、断线重连 |
| TCP 服务端 | 监听、多会话视图、单播与广播 |
| UDP | 绑定、组播成员关系、固定远端、回显 |
| 串口 | 参数配置、批量发送、驱动缓冲管理 |
| 通用 | 收发记录（HEX 悬停）、统计、日志中心、选项持久化（XML） |

同时演示了 `Jory.IOC` 容器组装 ViewModel、`Jory.Log` 日志接入与通信库 `Log.Factory` 桥接。

---

## 测试

三套测试工程均为控制台自检程序，直接运行对应 exe 即可：

| 工程 | 覆盖 | 用例数 |
|------|------|--------|
| `Tests/Functions.Tests` | 字符串/字节/十六进制工具 | 43 |
| `Tests/IOC.Tests` | 容器生命周期、注入方式、循环依赖 | 30 |
| `Tests/Communication.Tests` | 分包器、TCP/UDP/串口门面、重连、缓冲池 | 31 |

---

## 构建

Visual Studio 打开 `Jory.Toolkit.slnx`，选择 `Debug` / `Release` 生成；或命令行：

```bash
msbuild Jory.Common/Jory.Common.csproj /p:Configuration=Release
msbuild Jory.Communication/Jory.Communication.csproj /p:Configuration=Release
```

> `dotnet build` 对旧式 WPF 工程（`Jory.ToolkitDemo`）不适用（缺 XAML 标记编译目标）；两个类库可正常用 `dotnet build`。

---

## 许可证

本仓库**尚未指定许可证**。如需开源使用，请自行添加 `LICENSE` 文件（如 MIT）后再分发。
