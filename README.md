# Jory.Toolkit

一个面向 **.NET Framework 4.5+** 的 C# 个人工具集，适用于桌面（WPF/WinForms）与控制台程序。包含两层能力：

| 层 | 程序集 | 内容 |
|----|--------|------|
| 通用工具 | `Jory.Common.dll` | 依赖注入容器、日志封装、文件/目录/INI/XML 操作、字节与大小端转换、MVVM 基类、WPF 值转换器、枚举扩展、字符串/字节工具 |
| 通信栈 | `Jory.Communication.dll` | TCP 客户端/服务端、UDP、串口、HTTP 的统一连接抽象，含分包器、重连管理、缓冲池 |

> 仓库地址：https://github.com/JoryJang/JoryCommon

---

## 目录

- [环境要求](#环境要求)
- [获取与引用](#获取与引用)
- [目录结构](#目录结构)
- [命名空间说明](#命名空间说明)
- [模块用法](#模块用法)
  - [1. IOC 依赖注入容器（Jory.IOC）](#1-ioc-依赖注入容器joryioc)
  - [2. 日志封装 NLogger（Jory.Log）](#2-日志封装-nloggerjorylog)
  - [3. 文件与目录操作（Jory.Common）](#3-文件与目录操作jorycommon)
  - [4. 字节与大小端转换 EndianConverter（Jory.Common）](#4-字节与大小端转换-endianconverterjorycommon)
  - [5. MVVM 基类 ViewModelBase / PropertyChangedModel（Jory.Common）](#5-mvvm-基类-viewmodelbase--propertychangedmodeljorycommon)
  - [6. WPF 值转换器（Jory.Common）](#6-wpf-值转换器jorycommon)
  - [7. INI 文件读写 INIFile（Jory.Common）](#7-ini-文件读写-inifilejorycommon)
  - [8. XML 读写 XmlHelper（Jory.Common）](#8-xml-读写-xmlhelperjorycommon)
  - [9. 枚举扩展 EnumExtensions（Jory.Common）](#9-枚举扩展-enumextensionsjorycommon)
  - [10. 通用函数 Functions（Jory.Common）](#10-通用函数-functionsjorycommon)
  - [11. 其它小工具](#11-其它小工具)
- [构建](#构建)
- [许可证](#许可证)

---

## 环境要求

| 依赖 | 说明 |
|------|------|
| .NET Framework 4.5+ | 项目以 `TargetFrameworkVersion=v4.5` 编译（兼容 Mono / .NET Core 通过兼容包有限使用） |
| Visual Studio 2012+ | 工程为旧式 `.csproj` 格式（MSBuild 15.0） |
| NLog | 依赖的 `NLog.dll` 已内置在仓库 `NLog\NLog.dll`，无需通过 NuGet 安装 |
| WPF 程序集 | `PresentationCore` / `PresentationFramework` / `WindowsBase`（转换器、部分类型需要） |

---

## 获取与引用

```bash
git clone https://github.com/JoryJang/JoryCommon.git
```

引用方式（二选一）：

1. **直接引用工程**：在解决方案中“添加现有项目” `Jory.Common/Jory.Common.csproj`（通信模块为 `Jory.Communication/Jory.Communication.csproj`），然后对被引用的工程“添加引用 → 项目”。
2. **引用编译产物**：生成 `Jory.Common.dll` 后，连同 `NLog\NLog.dll` 一起复制到你的输出目录（`csproj` 通过 `HintPath` 引用 `NLog\NLog.dll`，请确保该文件随程序发布）。

---

## 目录结构

```
Jory.Toolkit/
├── Jory.Toolkit.slnx             # 解决方案
├── Jory.Common/                  # 通用工具工程（FW 4.5，输出 Jory.Common.dll）
│   ├── Jory.Common.csproj
│   ├── packages.config
│   ├── NLog/                     # 内置 NLog.dll 及 NLog 封装（Jory.Log）
│   │   ├── NLog.dll
│   │   └── NLogger.cs
│   ├── IOC/                      # 轻量级特性化依赖注入容器（Jory.IOC）
│   │   ├── Container.cs / ContainerExtension.cs
│   │   ├── DependencyDescriptor.cs / DependencyInjectAttribute.cs
│   │   ├── IContainer.cs / IRegistrator.cs / IResolver.cs / IRegistered.cs
│   │   └── IOC代码解读.md        # 容器完整实现文档（建议深入阅读）
│   ├── Converter/                # WPF IValueConverter / IMultiValueConverter 实现
│   │   ├── InverseConverter.cs                       # 合并优化：bool / Visibility / 数值 取反
│   │   ├── BooleanToVisibilityConverter.cs           # bool -> Visibility（支持反转 / Hidden）
│   │   ├── NullToVisibilityConverter.cs              # null -> Collapsed
│   │   ├── StringNullOrEmptyToVisibilityConverter.cs # 空串 -> Collapsed
│   │   ├── EnumToBooleanConverter.cs                 # 枚举 <-> bool（RadioButton 双向）
│   │   ├── EqualityConverter.cs                      # 值相等 -> bool / Visibility
│   │   └── MultiBooleanConverter.cs                  # 多值 bool 组合（Any / All）
│   ├── IO/                       # 文件 / 目录 / INI / XML 操作
│   │   ├── DirectoryHelper.cs    # 目录与文件操作（原 DirectoryHelper）
│   │   ├── FileHelper.cs         # 文件读写与文件夹遍历（原 FileHelper）
│   │   ├── INIFile.cs            # INI 文件读写
│   │   └── XmlHelper.cs          # XML 读写
│   ├── MVVM/                     # MVVM 通知属性基类
│   │   ├── ViewModelBase.cs      # MVVM ViewModel 基类
│   │   └── PropertyChangedModel.cs # 通知属性基类
│   ├── Extensions/               # 类型扩展
│   │   └── EnumExtensions.cs     # 枚举扩展（原 EnumExt）
│   ├── Binary/                   # 字节与大小端转换
│   │   └── EndianConverter.cs    # 大小端字节转换（原 EndianConverter）
│   ├── Diagnostics/              # 诊断与调试工具
│   │   ├── DumpHelper.cs         # 进程 MiniDump
│   │   └── StopwatchHelper.cs    # 代码计时
│   ├── System/                   # 系统 / 平台辅助
│   │   └── ConsoleManager.cs     # 控制台窗口显隐
│   ├── Utility/                  # 通用静态工具
│   │   └── Functions.cs          # 通用函数（字符串/字节/字节序/UI 线程）
│   └── Properties/AssemblyInfo.cs
├── Jory.Communication/           # 通信栈工程（输出 Jory.Communication.dll）
│   └── Jory.Communication.csproj
├── Jory.ToolkitDemo/             # WPF 示例程序（TCP / UDP / 串口面板）
├── Tests/                        # 单元测试（Functions / IOC / Communication）
└── packages/                     # NuGet 包（NLog）
```

---

## 命名空间说明

本库命名空间已统一在 `Jory.*` 根命名空间下，引用时请注意：

| 命名空间 | 包含模块 |
|----------|----------|
| `Jory.Common` | 文件 / 目录、字节转换、MVVM 基类、WPF 转换器、INI/XML 读写、枚举扩展、通用函数等全部公共模块 |
| `Jory.IOC` | IOC 容器（`Container`、`ContainerExtension`、`DependencyDescriptor`、特性与接口） |
| `Jory.Log` | `NLogger` 日志封装 |

---

## 模块用法

### 1. IOC 依赖注入容器（Jory.IOC）

轻量级、特性驱动的依赖注入容器，支持**单例 / 瞬态**生命周期、**构造 / 属性 / 方法**三种注入方式、**Key 命名多实现**、**开放泛型**、**自定义工厂**与 `Func<IResolver,object>` 回调，并兼容 `IServiceProvider`。完整实现解读见仓库内 [`IOC/IOC代码解读.md`](IOC/IOC代码解读.md)。

```csharp
using Jory.IOC;

public interface ILog { void Write(string msg); }
public class ConsoleLog : ILog { public void Write(string msg) => Console.WriteLine(msg); }

public interface IService { void Run(); }
public class MyService : IService
{
    private readonly ILog _log;
    public MyService(ILog log) { _log = log; }               // 构造函数注入
    [DependencyInject] public ILog ExtraLog { get; set; }    // 属性注入
    [DependencyInject] public void Init(ILog log) => log.Write("init"); // 方法注入
    public void Run() => _log.Write("run");
}

// —— 使用 ——
var container = new Container();
container
    .RegisterSingleton<ILog, ConsoleLog>()       // 单例
    .RegisterTransient<IService, MyService>();   // 瞬态

var svc = container.Resolve<IService>();
svc.Run();
```

常用 API：

```csharp
container.RegisterSingleton<IFoo, FooImpl>();
container.RegisterSingleton<IFoo, FooImpl>("keyA");
container.RegisterTransient<IService, MyService>();
container.RegisterTransient<IService>(r => new MyService(r.Resolve<ILog>())); // 工厂
container.Unregister<IFoo>();

var svc   = container.Resolve<IService>();
var svcA  = container.Resolve<IService>("keyA");
var maybe = container.TryResolve<IService>();   // 未注册返回 null，不抛异常
bool ok   = container.IsRegistered<IService>();
container.Dispose();                            // 统一释放其创建的可释放实例
```

> 循环依赖检测：构造期循环依赖会抛出含完整类型链的 `InvalidOperationException`，请在设计中避免。

### 2. 日志封装 NLogger（Jory.Log）

对 NLog 的极简封装。程序启动时调用一次 `Init()`，之后用 `WriteXxx` 写日志；退出前调用 `ShutDown()` 刷新。若程序目录存在 `NLog.config`，则自动采用该配置；否则内置控制台 + 异步文件（按级别分文件，存放于 `Logs/`）输出。

```csharp
using Jory.Log;

NLogger.Init();                       // 可选 fileName 指定日志文件名前缀
try
{
    NLogger.WriteInfo("程序启动");
    NLogger.WriteDebug("调试信息");
    NLogger.WriteWarn("警告");
    NLogger.WriteError("出错了", ex); // ex 为 Exception，可空
    NLogger.WriteFatal("致命错误", ex);
}
finally
{
    NLogger.ShutDown();
}
```

### 3. 文件与目录操作（Jory.Common）

`DirectoryHelper` 与 `FileHelper` 提供常用静态方法（功能略有重叠，按习惯选用）。

```csharp
using Jory.Common;

// DirectoryHelper
if (!DirectoryHelper.IsExistDirectory(@"D:\data")) DirectoryHelper.CreateDir(@"D:\data");
DirectoryHelper.WriteText(@"D:\data\a.txt", "hello", Encoding.UTF8);
string[] files = DirectoryHelper.GetFileNames(@"D:\data", "*.txt", isSearchChild: true);
long size = DirectoryHelper.GetFileSize(@"D:\data\a.txt");
DirectoryHelper.CopyFile(@"D:\data\a.txt", @"D:\data\b.txt");
DirectoryHelper.DeleteFile(@"D:\data\b.txt");

// FileHelper
FileHelper.WriteFile(@"D:\data\c.txt", "内容");
string text = FileHelper.ReadFile(@"D:\data\c.txt");
FileHelper.FileCoppy(@"D:\data\c.txt", @"D:\data\c2.txt");
long dirLen = FileHelper.GetDirectoryLength(@"D:\data");
```

### 4. 字节与大小端转换 EndianConverter（Jory.Common）

可在**大端 / 小端**之间转换基元类型与字节数组，自动判断是否与本机字节序一致（`IsSystemEndianMatch`）。内置 `BigEndian`、`LittleEndian`、`Default` 三个静态实例。

```csharp
using Jory.Common;

var conv = EndianConverter.BigEndian;     // 或 LittleEndian / Default
byte[] bytes = conv.GetBytes(0x1234);        // ushort -> 大端字节
ushort v = conv.ToUInt16(bytes, 0);

int  i  = conv.ToInt32(conv.GetBytes(123456), 0);
double d = conv.ToDouble(conv.GetBytes(3.14), 0);
bool b  = conv.ToBoolean(conv.GetBytes(true), 0);

// 切换默认端
EndianConverter.DefaultEndianType = EndianType.Big;  // Default 随之变为 BigEndian
```

### 5. MVVM 基类 ViewModelBase / PropertyChangedModel（Jory.Common）

用于 WPF/Silverlight 数据绑定的通知属性基类。

- `ViewModelBase`：抽象基类，实现 `INotifyPropertyChanged` + `IDisposable`，通过 `OnPropertyChanged()` 通知（支持 `[CallerMemberName]`）。
- `PropertyChangedModel`：更轻量的基类，提供 `SetProperty<T>(ref field, value)`（值变化时才赋值并通知），以及 `OnPropertyChanged()`。

```csharp
using Jory.Common;

public class MainViewModel : ViewModelBase
{
    private string _name;
    public string Name
    {
        get => _name;
        set { _name = value; OnPropertyChanged(); }   // 自动取属性名
    }
}

public class Setting : PropertyChangedModel
{
    private int _count;
    public int Count
    {
        get => _count;
        set => SetProperty(ref _count, value);        // 仅在变化时通知
    }
}
```

### 6. WPF 值转换器（Jory.Common）

均实现 `IValueConverter`（除 `MultiBooleanConverter` 为 `IMultiValueConverter`），可在 XAML 中直接引用（建议统一在 `Window.Resources` / `App.Resources` 声明为静态资源）。

```xml
<Window.Resources>
    <local:InverseConverter                        x:Key="Inverse"/>
    <local:BooleanToVisibilityConverter            x:Key="BoolToVisible"/>
    <local:NullToVisibilityConverter               x:Key="NullToVisible"/>
    <local:StringNullOrEmptyToVisibilityConverter  x:Key="EmptyToVisible"/>
    <local:EnumToBooleanConverter                  x:Key="EnumToBool"/>
    <local:EqualityConverter                       x:Key="Equals"/>
    <local:MultiBooleanConverter                   x:Key="MultiBool"/>
</Window.Resources>
```

- **`InverseConverter`** —— 合并自原 `InverseBoolenConverter` 与 `OppositeConverter` 并做了扩展与优化：支持 `bool` 取反、`Visibility` 在 `Visible` / `Collapsed` 间切换、常用数值类型（`int` / `double` / `decimal` 等）取相反数；双向绑定安全（`ConvertBack` 与 `Convert` 互为逆操作）。
- **`BooleanToVisibilityConverter`** —— `bool → Visibility`。参数支持：`Hidden`（不可见用 `Hidden` 而非 `Collapsed`）、`Inverse` / `!` / `Not`（反转结果）。支持 `ConvertBack`。
- **`NullToVisibilityConverter`** —— 对象为 `null → Collapsed`；参数同上（`Inverse`、`Hidden`）。单向。
- **`StringNullOrEmptyToVisibilityConverter`** —— 字符串为 `null` / 空 / 纯空白 `→ Collapsed`。单向。
- **`EnumToBooleanConverter`** —— 枚举 ↔ `bool`，`ConverterParameter` 设为枚举成员名，常用于 `RadioButton` 与枚举属性双向绑定。
- **`EqualityConverter`** —— 绑定值与参数是否相等 `→ bool`（目标为 `Visibility` 时自动转 `Visible` / `Collapsed`），优先按数值比较。单向。
- **`MultiBooleanConverter`** —— `IMultiValueConverter`，组合多个 `bool`（参数 `Any`：任一为真即真；默认 `All`：全为真才真），目标为 `Visibility` 时转可见性。

```csharp
// 代码中使用
var inv = new InverseConverter();
bool b = (bool)inv.Convert(true, typeof(bool), null, null);   // false

// RadioButton 与枚举属性双向绑定
// <RadioButton Content="模式A"
//              IsChecked="{Binding Mode, Converter={StaticResource EnumToBool}, ConverterParameter=A}"/>
// <RadioButton Content="模式B"
//              IsChecked="{Binding Mode, Converter={StaticResource EnumToBool}, ConverterParameter=B}"/>
```

```xml
<!-- 多值：两个开关都为 true 时按钮可用 -->
<Button IsEnabled="{Binding Mode, Converter={StaticResource MultiBool}}">
    <Button.IsEnabled>
        <MultiBinding Converter="{StaticResource MultiBool}">
            <Binding Path="IsReady"/>
            <Binding Path="IsOnline"/>
        </MultiBinding>
    </Button.IsEnabled>
</Button>
```

### 7. INI 文件读写 INIFile（Jory.Common）

读写标准 Windows INI 文件（基于 Win32 API），支持分区、键、类型化读写（int/bool/double）与字节数组。

```csharp
using Jory.Common;

var ini = new INIFile(@"D:\config.ini");
ini.WriteValue("Server", "IP", "127.0.0.1");
ini.WriteInt("Server", "Port", 8080);
ini.WriteBool("Server", "Enabled", true);

string ip   = ini.ReadValue("Server", "IP", "0.0.0.0");
int    port = ini.ReadInt("Server", "Port", 80);
bool   en   = ini.ReadBool("Server", "Enabled", false);

string[] sections = ini.GetSectionNames();
ini.DeleteKey("Server", "IP");
ini.DeleteAllSections();
```

### 8. XML 读写 XmlHelper（Jory.Common）

基于 XPath 的 XML 读写，支持实例方式与静态方式。

```csharp
using Jory.Common;

var xml = new XmlHelper(@"D:\data.xml");      // 构造时加载/创建文件
xml.AppendNode(...);                           // 追加节点
string val = xml.GetValue("/root/name");       // XPath 取值
string attr = xml.GetAttributeValue("/root/item", "id");
xml.RemoveNode("/root/old");
xml.Save();

// 静态方式
string s = XmlHelper.GetValue(@"D:\data.xml", "/root/name");
```

### 9. 枚举扩展 EnumExtensions（Jory.Common）

枚举与字典/字符串/描述互转，支持 `[Description]` 特性。

```csharp
using Jory.Common;

enum Color { [Description("红色")] Red, [Description("绿色")] Green }

string desc = EnumExtensions.GetDescription(Color.Red);              // "红色"
Dictionary<int, string> dict = EnumExtensions.GetDictionary(typeof(Color));
Dictionary<string, int> items = EnumExtensions.GetValueItems(typeof(Color));
int v = EnumExtensions.GetValue(typeof(Color), "Red");               // 0
string name = 0.ToEnumString(typeof(Color));                 // "Red"
```

### 10. 通用函数 Functions（Jory.Common）

字符串、字节、十六进制、字节序与 UI 线程辅助。

```csharp
using Jory.Common;

// 校验
bool a = Functions.IsAllDigits("123");              // true
bool b = Functions.IsIPv4Address("192.168.1.1");
bool c = Functions.IsMacAddress("00-1B-2C-3D-4E-5F");
bool d = Functions.IsHexSequence("1A2F");

// 字节 / 十六进制
byte[] buf = Functions.HexToBytes("1A2F");
string hex = buf.ToHexString();                     // 扩展方法："1A2F"
string asc = Functions.HexToAsciiString("4869");     // "Hi"
string rev = "abcd".Reverse();

// 字节数组扩展
short  s = buf.ReadBigEndianInt16(0);
int    i = buf.ReadBigEndianInt32(0);
byte[] slice = buf.Slice(0, 2);

// 大端打包
byte[] b16 = ((short)0x1234).ToBigEndianBytes();
byte[] b32 = 0x12345678.ToBigEndianBytes();
byte[] b64 = 0x123456789ABCDEF0L.ToBigEndianBytes();

// UI 线程（WPF 可用）
Functions.InvokeOnUiThread(() => { textBox.Text = "更新"; });
Functions.InvokeAsyncOnUiThread(() => { /* 异步 */ });
```

### 11. 其它小工具

```csharp
using Jory.Common;

// StopwatchHelper —— 计量代码耗时（返回毫秒）
long ms = StopwatchHelper.Execute(() =>
{
    // 被测代码
});

// DumpHelper —— 写出进程 MiniDump（用于崩溃现场保存）
DumpHelper.Write();                          // 默认文件名
DumpHelper.Write("crash.dmp", DumpType.MiniDumpNormal);

// ConsoleManager —— 控制台窗口显隐（适用于“Windows 应用程序”附带控制台调试）
ConsoleManager.Show();
ConsoleManager.Hide();
ConsoleManager.Toggle();
```

---

## 构建

使用 Visual Studio 打开 `Jory.Toolkit.slnx`（或 `Jory.Common/Jory.Common.csproj` / `Jory.Communication/Jory.Communication.csproj`），选择 `Debug` / `Release` 后生成即可，产出 `Jory.Common.dll` 与 `Jory.Communication.dll`。也可使用命令行：

```bash
msbuild Jory.Common/Jory.Common.csproj /p:Configuration=Release
msbuild Jory.Communication/Jory.Communication.csproj /p:Configuration=Release
```

> 注意：本机若访问 `github.com` 出现 TLS 证书吊销检查报错（`CRYPT_E_NO_REVOCATION_CHECK`），属网络/证书环境限制，与代码无关。

---

## 许可证

本仓库**尚未指定许可证**。如需开源使用，请自行添加 `LICENSE` 文件（如 MIT）后再分发。
