# Jory.Toolkit

面向 **.NET Framework 桌面与上位机开发** 的个人 C# 工具集，由两个相互独立的类库组成：

| 库 | 程序集 | 目标框架 | 内容 |
|----|--------|----------|------|
| **Jory.Common** | `Jory.Common.dll` | .NET Framework 4.5 | 依赖注入容器、日志封装、IO/INI/XML、字节序转换、MVVM 基类、WPF 转换器、字符串/字节工具 |
| **Jory.Communication** | `Jory.Communication.dll` | .NET Framework 4.6.2 | TCP 客户端/服务端、UDP、串口的统一通信抽象，含分包器、自动重连、缓冲池 |

两个库按需引用、互不依赖（Demo 同时用到两者）。适用于 WPF / WinForms / 控制台程序，尤其适合工业上位机、设备监控类软件的基础层。

> 仓库地址：https://github.com/JoryJang/Jory.Toolkit

---

## 目录

- [环境要求](#环境要求)
- [获取与引用](#获取与引用)
- [解决方案结构](#解决方案结构)
- [命名空间速查](#命名空间速查)
- [Jory.Common 模块](#jorycommon-模块)
  - [IOC 依赖注入容器](#1-ioc-依赖注入容器joryioc)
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

特性驱动、零依赖的轻量容器：支持单例/瞬态生命周期、构造/属性/方法三种注入、Key 命名多实现、开放泛型、自定义工厂，兼容 `IServiceProvider`。构造期循环依赖会抛出含完整类型链的异常。

```csharp
using Jory.IOC;

public class MyService : IService
{
    private readonly ILog _log;
    public MyService(ILog log) { _log = log; }               // 构造函数注入
    [DependencyInject] public ILog ExtraLog { get; set; }    // 属性注入
}

var container = new Container();
container.RegisterSingleton<ILog, ConsoleLog>()
         .RegisterTransient<IService, MyService>();

var svc = container.Resolve<IService>();
var svcA = container.Resolve<IService>("keyA");     // Key 命名多实现
var maybe = container.TryResolve<IService>();       // 未注册返回 null
container.Dispose();                                // 统一释放其创建的可释放实例
```

> 容器的完整实现解读见 [`Jory.Common/IOC/IOC代码解读.md`](Jory.Common/IOC/IOC代码解读.md)。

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
