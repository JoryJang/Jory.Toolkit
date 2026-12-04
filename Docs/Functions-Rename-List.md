# Functions 方法重命名清单

> 范围：`Utility/Functions.cs`（`Jory.Common.Functions`）
> 原则：不保留 `[Obsolete]` 旧名别名，直接切换；同步修改仓库内全部调用点、测试、Demo 与 README。
> 统计：**29 个公开成员改名**（含 6 组重载拆分）、**3 个方法删除**、**10 组参数名调整**；无新增/删除功能。

---

## 一、目录与文件操作

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `CreateDir(string DirPathFull)` | `EnsureDirectory(string path)` | ①`Dir` 是缩写，不符合 .NET 全词命名习惯；②`Create` 暗示"每次都会新建"，实际实现是"不存在才创建"，`Ensure` 才是准确语义；③配套参数 `DirPathFull` 为 PascalCase，违反参数 camelCase 规范 |
| `CreateFile(string FilePathFull)` | `EnsureFile(string path)` | 同上；另 `File.Create` 在文件已存在时会截断，`Ensure` 明确表示"已存在则不动"，消除调用方的语义误判 |

> 遗留：两者返回值恒为 `true`，`bool` 无信息量（原清单第 15 项）。本轮只改名不动契约，避免同时改变调用方对返回值的判定。

---

## 二、字符串与字符校验

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `IsDigit(string str)` | `IsAllDigits(string value)` | 与 BCL `char.IsDigit(char)` 同名但语义完全不同（整串全为数字）。同名不同义+仅靠参数类型区分重载，是典型的误读源。`All` 点明"全部字符" |
| `IsLetter(string str)` | `IsAllLetters(string value)` | 同上；实测 `'中'` 也判为字母，语义需在名字上体现为"整串皆字母"而非"是否字母" |
| `IsNumericOrLetter(string str)` | `IsAlphanumeric(string value)` | ①`Numeric` 在 .NET 语境指**数值类型**（可含小数点/正负号），而实现判定的是**数字字符**，名实不符；②词序与 BCL `char.IsLetterOrDigit` 相反，同一概念两种顺序；③`Alphanumeric` 是该语义的通用术语，无歧义 |
| `IsValidIPAddress(string ipStr)` | `IsIPv4Address(string address)` | ①`Valid` 前缀在全部 `Is*` 方法中是孤例（其余均无），删除以统一族内风格；②实现只接受点分十进制 IPv4，`IPv4` 让能力边界显式；③`ipStr` 的 `str` 后缀冗余 |
| `IsValidMacAddress(string macStr)` | `IsMacAddress(string address)` | 同上；`Mac` 本身即"地址"，无需再加 `Address` 之外的修饰 |
| `IsHexString(string str)` | `IsHexSequence(string value)` | 与 `IsHexDigit(char)` 不成对：一个是"单个字符"，一个是"整串"，但 `String` 后缀无法表达这一层级差异。`Sequence` 表明是对序列整体校验，且不暗示"定长/成对" |
| `ReverseString(string str)` | `Reverse(this string value)` | ①`动词+名词` 结构与本类 `XToY` 家族不一致；②改为扩展方法后调用形式为 `str.Reverse()`，符合"对自身操作"的语义；③原归属"字符串与字符校验"区，去掉 `String` 后不再与校验方法混淆 |
| `RemoveWhiteSpace(this string str)` | `RemoveWhitespace(this string value)` | `whitespace` 是单一复合词，不应拆写为 `WhiteSpace`；BCL 中的 `char.IsWhiteSpace` 属历史遗留拼写，不宜作为新 API 的范本 |

### 删除的方法

| 方法 | 删除理由 | 替代 |
|---|---|---|
| `CharToString(char ch)` | 方法体仅 `ch.ToString()`，零附加价值；保留会让调用方多一跳，也削弱"工具类应提供能力而非包装 BCL"的边界 | 直接 `ch.ToString()` |
| `IsDigit(char ch)` | 方法体仅 `return char.IsDigit(ch)`，与 BCL 完全等价 | `char.IsDigit(ch)` |
| `IsLetter(char ch)` | 方法体仅 `return char.IsLetter(ch)`，与 BCL 完全等价 | `char.IsLetter(ch)` |

> 删除后 `IsAllDigits` / `IsAllLetters` / `IsAlphanumeric` 内部直接调用 BCL，库内不再存在"两套判据"。

---

## 三、UI 线程调度与可视化树

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `BeginInvokeOnUiThread(Action action)` | `InvokeAsyncOnUiThread(Action action)` | ①`BeginInvoke` 是 **WinForms** `Control.BeginInvoke` 的术语，WPF 的对应概念是 `Dispatcher.BeginInvoke`，方法名沿用旧平台词汇会误导；②与同组的 `InvokeOnUiThread` 无法构成对称（`Begin`/`Invoke` 不是一对），改为 `Invoke`/`InvokeAsync` 才表达"同步 vs 异步"这一真实差异 |
| `FindFirstVisualChild<T>(DependencyObject obj, string childName)` | `FindVisualChild<T>(DependencyObject element, string name)` | ①方法只返回第一个匹配项，`First` 属冗余修饰（不存在"FindAll…"作对照）；②`obj` 是弱语义占位名，`element` 表明这是可视化树节点；③递归调用点一并更新 |
| `FindFirstVisualAncestor<T>(DependencyObject obj)` | `FindVisualAncestor<T>(DependencyObject element)` | 同上；另修正了实现与注释的矛盾——原注释写"从父级开始"，实现却从起点自身开始匹配。现实现从 `GetParent` 起步，与 `Ancestor` 语义一致 |

---

## 四、结构体 Marshal 互转

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `StructCollectionToBytes<T>(IList<T> collection)` | `StructsToBytes<T>(IList<T> collection)` | 与同区 `StructToBytes` / `BytesToStruct` 不成对：单数与集合混用 `Struct`+`Collection`。`StructsToBytes` 与 `StructToBytes` 构成"单个 / 多个"的自然重载关系，读起来即知差别 |

> `BytesToStruct` / `StructToBytes` 保留：动词+目标类型，方向明确，无需改。

---

## 五、端序转换（本轮改动最集中的一块）

### 5.1 写：整数 → 大端字节（原 `Int*ToBytes`）

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `Int16ToBytes(short data)` | `ToBigEndianBytes(this short value)` | **原名完全不体现"大端"**。`BitConverter.GetBytes` 是**小端**，两组 API 名字看不出差异，选错即产生字节序错误且难以从代码审阅中发现。新名把端序写进方法名，并改为扩展方法支持 `0x1234.ToBigEndianBytes()` |
| `Int32ToBytes(int data)` | `ToBigEndianBytes(this int value)` | 同上；与不同字节宽度构成重载族 |
| `Int64ToBytes(long data, int length = 8)` | `ToBigEndianBytes(this long value, int byteCount = 8)` | 同上；参数 `length` 易与"数组长度"混淆，`byteCount` 明确是"输出字节数" |

> 调用方注意：`ToBigEndianBytes(0x1234)` 会命中 `int` 重载（输出 4 字节）。需要 2 字节时必须显式 `(short)`，测试与 Demo 已按此修正。

### 5.2 读：字节 → 整数（原 `ToBigEndianInt*`）

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `ToBigEndianInt16(this byte[] array, int begIndex = 0)` | `ReadBigEndianInt16(this byte[] data, int offset = 0)` | ①`ToBigEndian` 的方向含糊：既可理解为"转成大端"（写），也可理解为"按大端解释"（读）。与 5.1 的 `ToBigEndianBytes` 并存时，仅凭名字无法判断谁是写入侧；统一为 `Read`（读）/ `ToBigEndianBytes`（写）后方向自明；②`begIndex` 是缩写，`offset` 与 `Stream` / `Buffer.BlockCopy` / `Array.Copy` 的术语一致；③同族参数名由 `array`/`data` 两种统一为 `data` |
| `ToBigEndianInt32(this byte[] data, int begIndex = 0)` | `ReadBigEndianInt32(this byte[] data, int offset = 0)` | 同上 |
| `ToBigEndianInt64(this byte[] data, int begIndex = 0)` | `ReadBigEndianInt64(this byte[] data, int offset = 0)` | 同上 |
| `ToBigEndianUInt64(this byte[] data)` | `ReadBigEndianUInt64(this byte[] data, int offset = 0)` | 同上；原方法**缺 `offset` 参数**，与 16/32/64 位版本不对称，本次补齐（默认 0，不改变既有调用） |
| `SubarrayToBigEndianInt32(this byte[] array, int begIndex, int length)` | `ReadBigEndianInt32(this byte[] data, int offset, int length)` | ①`Subarray` 暗示会创建子数组，实现并未创建，名实不符；②作为"按指定字节数读取"的变体，与被重载的 4 字节版本共享方法名更自然，靠 `length` 参数区分；③`int` 返回值即"至多 4 字节"，无需在名里重复 32 |

### 5.3 原位端序交换

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `SwapEndian32(byte[] source, int length = 0, bool inPlace = true, bool reverseTail = false)` | `SwapByteOrderPer4Bytes(byte[] source, int length = 0, bool inPlace = true, bool reverseTail = false)` | ①`32` 歧义严重：可读作"32 位字"也可误读为"32 字节"，而同文件已有 `Int32ToBytes`、`ToBigEndianInt32` 两个含 "32" 的成员，三者极易混淆；②实现真实行为是"每 4 字节一组、反转组内顺序"，新名直述行为而非尺寸代号 |

---

## 六、Hex / Binary / 切片

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `ToHexStr(this byte b)` | `ToHexString(this byte value)` | 同族存在 `ToHexStr` / `ToHexString` 两种拼法（`Str` 缩写与全词并存）且分属不同区段，调用方需记忆两套。统一为 `ToHexString`，靠参数类型构成重载 |
| `ToHexStr(this IEnumerable<byte> array, string separator = "")` | `ToHexString(this IEnumerable<byte> values, string separator = "")` | 同上；`array` 实为 `IEnumerable<byte>`，更名为 `values` 以免误以为一定能索引 |
| `ToHexString(int dataInt, int Len = 2)` | `ToHexString(int value, int minDigits = 2)` | 参数 `Len` 为 PascalCase，违反参数 camelCase 规范；`minDigits` 说明"最小宽度、不足补 0、超出不截断"，比 `Len` 更准确 |
| `HexToByteArray(string hex)` | `HexToBytes(string hex)` | ①`ByteArray` 名词堆叠，而同类成员为 `HexToBinaryString` / `HexToASCII`，后缀分别用"ByteArray"/"String"/"ASCII"，三种粒度混用；②`HexToBytes` 与 `ToBigEndianBytes` / `Slice` 的"字节"术语统一 |
| `HexToASCII(string hex)` | `HexToAsciiString(string hex)` | ①`ASCII` 全大写缩写不符合 PascalCase（.NET 中 `Encoding.ASCII` 是常量/属性名，方法名不用全大写）；②返回值是 `string`，后缀点明结果类型，与 `HexToBinaryString` 对齐 |

> `BinaryToHexString` / `HexToBinaryString` 保留：二者互为逆运算，方向已在名字中表达，且对称性完好，无需为改名而改名。

### 数组切片

| 旧名 | 新名 | 为什么改 |
|---|---|---|
| `GetRange(this byte[] sourceArray, int sourceIndex, int length)` | `Slice(this byte[] source, int offset, int length)` | ①`GetRange` 是 `DataTable`/`DataSet` 时代的动词短语，在 .NET 4.5+ 语境已不流行；②`sourceIndex` 与返回类型无对应关系，`offset` 更短且与 5.2 系列一致；③`Slice` 是该操作的通用术语（Rust/Python/Go 同名语义） |
| `GetRange(this Array sourceArray, int sourceIndex, int length)` → `Array` | `Slice<T>(this T[] source, int offset, int length)` → `T[]` | ①原版返回弱类型 `Array`，与 `byte[]` 版同名却返回类型不同，调用方拿到 `Array` 还要再转；②改为泛型 `T[]` 后返回强类型，`byte[]` 版仍保留 `Buffer.BlockCopy` 的快路径；③多维数组不再被静默按一维展平（`T[]` 不匹配多维数组，编译期即阻止误用） |

---

## 七、参数名调整汇总

| 方法 | 旧参数 | 新参数 | 理由 |
|---|---|---|---|
| `EnsureDirectory` / `EnsureFile` | `DirPathFull` / `FilePathFull` | `path` | PascalCase 违反参数命名规范；`Dir` 为缩写 |
| `IsIPv4Address` / `IsMacAddress` | `ipStr` / `macStr` | `address` | `str` 类型后缀冗余，且方法签名已声明 `string` |
| `IsAllDigits` / `IsAllLetters` / `IsAlphanumeric` / `IsHexSequence` | `str` | `value` | 同上；族内统一 |
| `Reverse` / `RemoveWhitespace` | `str` | `value` | 同上 |
| `SerializeToXml` | `ob` | `value` | 无意义缩写（原文 `ob` 来自 Object） |
| `FindVisualChild` / `FindVisualAncestor` | `obj` / `childName` | `element` / `name` | `obj` 过于泛化；`name` 已在 XML 注释说明取 `FrameworkElement.Name` |
| `ToBigEndianBytes(long)` | `length` | `byteCount` | 与"数组 length"区分，明确为输出字节数 |
| `ToHexString(int)` | `dataInt` / `Len` | `value` / `minDigits` | 首参数已是 `int`，`dataInt` 冗余；`Len` 为 PascalCase 且语义不明 |
| `SwapByteOrderPer4Bytes` | `source` / `length` | 不变 | 语义已准确 |
| `ReadBigEndianInt16/32/64/UInt64` | `array` / `data` / `begIndex` | `data` / `offset` | 同族参数名统一；`begIndex` 缩写 |
| `Slice` | `sourceArray` / `sourceIndex` | `source` / `offset` | 同上 |

---

## 八、有意保留（未改名）与理由

| 成员 | 保留理由 |
|---|---|
| `SerializeToXml` / `DeserializeFromXml` | 序列化术语标准，"To/From + 格式"方向清晰。真正的失配在**测试 Run 名**曾写作 `SaveToXml`/`LoadFromXml`，已同步为方法真名 |
| `BinaryToHexString` / `HexToBinaryString` | 互为逆运算，方向明确且对称 |
| `BytesToStruct` / `StructToBytes` | 动词+目标类型，与 `StructsToBytes` 构成单个/多个的自然关系 |
| `IsHexDigit(char)` | 与 BCL `char.IsDigit` 同构，且实现为自有逻辑（非转发） |
| `ToObservableCollection` / `GetSerialPortNames` / `InvokeOnUiThread` | 语义准确，无歧义 |
| 类名 `Functions` | 本轮只改方法名。按域拆类（`StringExtensions` / `ByteConverter` / `StructMarshaller` / `DispatcherHelper` / `VisualTreeHelper`）属第④步，影响面远大于改名，需单独评审 |

---

## 九、影响面

| 项目 | 数量 / 说明 |
|---|---|
| 破坏性变更 | 29 个公开成员改名 + 3 个方法删除 + 10 组参数名变更；**未保留 `[Obsolete]` 旧名**，按需求直接切换 |
| 仓库内更新文件 | 12 个：`Utility/Functions.cs`、`Tests/Functions.Tests/Program.cs`、Demo 9 个文件、`README.md` |
| 库外项目 | `Jory.Common.dll` 为共享库，库外引用方需同步改名；无法从本仓库判断具体清单 |
| 测试 | 43 项全部通过（原 46 项中删除 3 项字符包装用例，编号重排为 43，无功能覆盖损失） |
| 构建 | 库 + 测试项目 `Rebuild` 均为 0 警告 0 错误（库以 `DocumentationFile` 生成校验，确认 XML 注释的 `<param>` 名与签名一致） |
| Demo 工程 | 老式 WPF `v4.5.2` 工程（`ToolsVersion=15.0`）。`dotnet build` 不执行 XAML 代码生成，MSBuild 被本环境策略拦截，故无法在此环境编译验证；改动的 40 余处调用点已逐条核对 |
| 换行 / 编码 | 各文件原有 CRLF / LF 与 BOM 状态保持不变；`git diff --check` 无空白错误 |

### README 同步修正

原 `### 10. 通用函数 Functions` 示例中的 `IsNumeric`、`IsValidIP`、`IsValidMac`、`IsHexStr`、`ToShort`、`ToInt32` **六个方法在代码中并不存在**，示例无法编译。本轮按实际 API 重写该示例，并补充大端打包用法。

---

## 十、后续（原清单 ②③④）

1. **② 统一 Hex 清洗规则**：`IsHexSequence` 认 `0x`、`HexToBytes` 认 `0x`+空格+连字符、`HexToBinaryString` 认空格/连字符但不认 `0x`——三套规则需收敛为一套，否则改名后仍会"校验通过但解析失败"。
2. **③ 与 `Binary/EndianConverter.cs`、`IO/DirectoryHelper.cs`、`IO/FileHelper.cs` 收敛重复实现**：当前 `ReadBigEndianInt32` 与 `EndianConverter.BigEndian.ToInt32`、`EnsureDirectory` 与 `DirectoryHelper.CreateDir` 仍是两套。
3. **④ 按域拆类**并评估 `System.Windows` 依赖外泄问题（通用库无法被非 UI 项目引用）。
