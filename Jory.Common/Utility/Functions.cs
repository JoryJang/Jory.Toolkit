using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.IO.Ports;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Xml.Serialization;

namespace Jory.Common
{
    /// <summary>
    /// 通用静态工具类，覆盖文件目录操作、字节与数值的端序转换、十六进制与字符串编解码、
    /// IP/MAC 地址校验、UI 线程调度等跨模块公共能力。所有成员均为无状态静态方法。
    /// </summary>
    public static class Functions
    {
        #region 文件与目录操作

        /// <summary>
        /// 确保目录存在，不存在时创建（含缺失的父级目录）。
        /// </summary>
        /// <param name="path">目录全路径。</param>
        /// <returns>恒为 true；创建失败时抛出 IO 异常。</returns>
        public static bool EnsureDirectory(string path)
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }

            return true;
        }

        /// <summary>
        /// 确保文件存在，不存在时创建空文件；已存在时不做任何操作。
        /// </summary>
        /// <param name="path">文件全路径，父目录须已存在。</param>
        /// <returns>恒为 true；创建失败时抛出 IO 异常。</returns>
        public static bool EnsureFile(string path)
        {
            if (!File.Exists(path))
            {
                using (FileStream fs = File.Create(path))
                {
                }
            }
            return true;
        }

        #endregion 文件与目录操作


        #region 字符串与字符校验

        /// <summary>
        /// 判断字符串是否全部由数字字符组成。采用 char.IsDigit 语义，
        /// 除 ASCII 0-9 外，全角数字与其他 Unicode 数字字符同样判定为数字。
        /// </summary>
        /// <param name="value">待判断的字符串。</param>
        /// <returns>全部为数字返回 true；null、空串或含任一非数字字符返回 false。</returns>
        public static bool IsAllDigits(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsDigit(value[i]) == false)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 判断字符串是否全部由字母字符组成。采用 char.IsLetter 语义，
        /// 汉字、假名等 Unicode 字母同样判定为字母。
        /// </summary>
        /// <param name="value">待判断的字符串。</param>
        /// <returns>全部为字母返回 true；null、空串或含任一非字母字符返回 false。</returns>
        public static bool IsAllLetters(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsLetter(value[i]) == false)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// 判断字符串是否仅由字母与数字字符组成，语义同 char.IsLetterOrDigit。
        /// </summary>
        /// <param name="value">待判断的字符串。</param>
        /// <returns>仅含字母与数字返回 true；null、空串或含其他字符返回 false。</returns>
        public static bool IsAlphanumeric(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                if (char.IsLetterOrDigit(value[i]) == false)
                {
                    return false;
                }
            }
            return true;
        }

        /// <summary>IPv4 点分十进制地址匹配表达式，编译后复用</summary>
        private static readonly Regex IpAddressRegex = new Regex(
            @"^((0|1[0-9]{0,2}|2[0-9]{0,1}|2[0-4][0-9]|25[0-5]|[3-9][0-9]{0,1})\.){3}(0|1[0-9]{0,2}|2[0-9]{0,1}|2[0-4][0-9]|25[0-5]|[3-9][0-9]{0,1})\z",
            RegexOptions.Compiled);

        /// <summary>
        /// 判断字符串是否为 IPv4 点分十进制地址，四段取值均为 0 至 255。
        /// </summary>
        /// <param name="address">待判断的地址字符串。</param>
        /// <returns>合法返回 true；null、空串或格式不符返回 false。</returns>
        public static bool IsIPv4Address(string address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return false;
            }

            return IpAddressRegex.IsMatch(address);
        }

        /// <summary>MAC 地址匹配表达式，六组两位十六进制数，组间分隔符须一致，编译后复用</summary>
        private static readonly Regex MacAddressRegex = new Regex(
            @"^[0-9A-Fa-f]{2}(?<sep>[:.-])(?:[0-9A-Fa-f]{2}\k<sep>){4}[0-9A-Fa-f]{2}\z",
            RegexOptions.Compiled);

        /// <summary>
        /// 判断字符串是否为六组两位十六进制的 MAC 地址，组间分隔符须一致。
        /// 支持的分隔符为 : . -，例如 00:1A:2B:3C:4D:5E、00-1A-2B-3C-4D-5E。
        /// </summary>
        /// <param name="address">待判断的 MAC 地址字符串。</param>
        /// <returns>合法返回 true；null、空串或格式不符返回 false。</returns>
        public static bool IsMacAddress(string address)
        {
            if (string.IsNullOrEmpty(address))
            {
                return false;
            }

            return MacAddressRegex.IsMatch(address);
        }

        /// <summary>
        /// 判断字符是否为十六进制数字，仅接受 0-9、A-F、a-f。
        /// </summary>
        /// <param name="ch">待判断的字符。</param>
        /// <returns>是十六进制数字返回 true，否则返回 false。</returns>
        public static bool IsHexDigit(char ch)
        {
            return (ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'F') || (ch >= 'a' && ch <= 'f');
        }

        /// <summary>
        /// 判断字符串是否为十六进制序列。
        /// 采用统一清洗规则：忽略所有空白字符与连字符“-”，允许 "0x"/"0X" 前缀，前缀后至少一位十六进制数字。
        /// </summary>
        /// <param name="value">待判断的字符串。</param>
        /// <returns>合法返回 true；null、空串、仅前缀或含非十六进制字符返回 false。</returns>
        public static bool IsHexSequence(string value)
        {
            string normalized;
            return TryNormalizeHex(value, out normalized);
        }

        /// <summary>
        /// 统一的十六进制清洗规则，IsHexSequence / HexToBytes / HexToBinaryString 共用：
        /// 忽略所有空白字符与连字符“-”，允许可选的 "0x"/"0X" 前缀，
        /// 剩余部分必须全部为十六进制数字且至少一位。
        /// </summary>
        /// <param name="value">待清洗的字符串。</param>
        /// <param name="normalized">清洗结果：去除分隔符与前缀后的十六进制数字串（可能为奇数位）。</param>
        /// <returns>符合统一规则返回 true；null、空串、仅前缀或含非法字符返回 false。</returns>
        private static bool TryNormalizeHex(string value, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrEmpty(value)) return false;

            StringBuilder sb = new StringBuilder(value.Length);
            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c) || c == '-')
                    continue;

                sb.Append(c);
            }

            int startIndex = 0;
            if (sb.Length >= 2 && sb[0] == '0' && (sb[1] == 'x' || sb[1] == 'X'))
            {
                startIndex = 2;
            }

            if (startIndex >= sb.Length) return false;

            for (int i = startIndex; i < sb.Length; i++)
            {
                if (!IsHexDigit(sb[i])) return false;
            }

            normalized = sb.ToString(startIndex, sb.Length - startIndex);
            return true;
        }

        /// <summary>
        /// 反转字符串的 UTF-16 码元顺序。
        /// </summary>
        /// <param name="value">源字符串。</param>
        /// <returns>反转结果；null 或空串原样返回。代理对会被拆散，增补平面字符不保证可读。</returns>
        public static string Reverse(this string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            char[] arr = value.ToCharArray();
            Array.Reverse(arr);
            return new string(arr);
        }

        /// <summary>
        /// 移除字符串中所有空白字符（空格、制表符、换行等）。
        /// </summary>
        /// <param name="value">源字符串。</param>
        /// <returns>移除空白后的字符串；null 或空串原样返回。</returns>
        public static string RemoveWhitespace(this string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            StringBuilder sb = new StringBuilder(value.Length);

            foreach (char c in value)
            {
                if (!char.IsWhiteSpace(c))
                    sb.Append(c);
            }

            return sb.ToString();
        }

        #endregion 字符串与字符校验


        #region XML 序列化

        /// <summary>
        /// 将 XML 文件反序列化为指定类型的对象。
        /// </summary>
        /// <typeparam name="T">目标类型。</typeparam>
        /// <param name="path">XML 文件路径。</param>
        /// <returns>反序列化结果；文件不存在或解析失败返回 default(T)。</returns>
        public static T DeserializeFromXml<T>(string path)
        {
            if (!File.Exists(path))
            {
                return default(T);
            }
            try
            {
                XmlSerializer xmlzer = new XmlSerializer(typeof(T));
                using (StreamReader sr = new StreamReader(path))
                {
                    T result = (T)xmlzer.Deserialize(sr);
                    return result;
                }
            }
            catch (Exception ex)
            {
                //MessageBox.Show("解析文件失败，" + ex.Message);
                System.Diagnostics.Trace.TraceError("{0}", ex);
                return default(T);
            }
        }

        /// <summary>
        /// 将对象序列化为 XML 文件，父目录不存在时自动创建。
        /// </summary>
        /// <typeparam name="T">源类型。</typeparam>
        /// <param name="value">待序列化的对象。</param>
        /// <param name="path">目标文件路径。</param>
        /// <returns>写入成功返回 true；发生异常返回 false。</returns>
        public static bool SerializeToXml<T>(T value, string path)
        {
            try
            {
                var serializer = new XmlSerializer(typeof(T));
                var dPath = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dPath) && !Directory.Exists(dPath))
                {
                    Directory.CreateDirectory(dPath);
                }

                using (var fs = new FileStream(path, FileMode.Create))
                using (var sw = new StreamWriter(fs))
                {
                    serializer.Serialize(sw, value);
                }
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceError("{0}", ex);
                return false;
            }
        }

        #endregion XML 序列化


        #region 集合工具

        /// <summary>
        /// 其他集合转ObservableCollection
        /// </summary>
        /// <typeparam name="TSource"></typeparam>
        /// <param name="source"></param>
        /// <returns></returns>
        public static ObservableCollection<TSource> ToObservableCollection<TSource>(this IEnumerable<TSource> source)
        {
            if (source == null)
            {
                return new ObservableCollection<TSource>();
            }
            return new ObservableCollection<TSource>(source);
        }

        #endregion 集合工具


        #region 串口

        /// <summary>
        /// 获取串口列表
        /// </summary>
        /// <returns></returns>
        public static string[] GetSerialPortNames()
        {
            try
            {
                return SerialPort.GetPortNames();
            }
            catch
            {
            }
            return new string[0];
        }

        #endregion 串口


        #region UI 线程调度

        /// <summary>
        /// 在 UI 线程上同步执行操作。
        /// 若当前已在 UI 线程或调度器不可用，则直接执行。
        /// </summary>
        public static void InvokeOnUiThread(Action action)
        {
            if (action == null) return;

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
                dispatcher.Invoke(action);
            else
                action();
        }

        /// <summary>
        /// 在 UI 线程上异步执行操作（不阻塞调用线程，不等待执行完成）。
        /// 若当前已在 UI 线程或调度器不可用，则直接同步执行。
        /// </summary>
        public static void InvokeAsyncOnUiThread(Action action)
        {
            if (action == null) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                action();
                return;
            }

            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(action);
            }
            else
            {
                action();
            }
        }

        #endregion UI 线程调度


        #region 可视化树查找

        /// <summary>
        /// 在可视化树中深度优先查找第一个指定类型且 Name 相符的可视子对象。
        /// </summary>
        /// <typeparam name="T">目标依赖对象类型。</typeparam>
        /// <param name="element">查找的起点对象。</param>
        /// <param name="name">子对象的 Name（FrameworkElement.Name 属性值）。</param>
        /// <returns>匹配到的子对象；未找到返回 null。</returns>
        public static T FindVisualChild<T>(DependencyObject element, string name) where T : DependencyObject
        {
            if (element == null) return null;

            int count = VisualTreeHelper.GetChildrenCount(element);
            for (int i = 0; i < count; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(element, i);
                if (child != null && child is T && child is FrameworkElement fe && fe.Name == name)
                {
                    return (T)child;
                }
                else
                {
                    T childOfChild = FindVisualChild<T>(child, name);
                    if (childOfChild != null)
                    {
                        return childOfChild;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// 沿可视化树向上查找第一个指定类型的祖先对象，从起点的父级开始搜索，不含起点自身。
        /// </summary>
        /// <typeparam name="T">目标祖先类型。</typeparam>
        /// <param name="element">起始对象。</param>
        /// <returns>匹配到的祖先对象；未找到返回 null。</returns>
        public static T FindVisualAncestor<T>(DependencyObject element) where T : DependencyObject
        {
            if (element == null) return null;

            DependencyObject current = VisualTreeHelper.GetParent(element);
            while (current != null && !(current is T))
            {
                current = VisualTreeHelper.GetParent(current);
            }

            return current as T;
        }

        #endregion 可视化树查找


        #region 结构体与字节互转 (Marshal)

        /// <summary>
        /// 将字节数组转换为结构体
        /// </summary>
        /// <param name="bytes">字节数组</param>
        /// <param name="startIndex">起始索引，取值 0 至数组长度</param>
        /// <returns>转换出的结构体；剩余字节不足结构体大小时返回 default(T)</returns>
        /// <exception cref="ArgumentNullException"><paramref name="bytes"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="startIndex"/> 为负或大于数组长度</exception>
        public static T BytesToStruct<T>(byte[] bytes, int startIndex = 0) where T : struct
        {
            if (bytes == null)
            {
                throw new ArgumentNullException(nameof(bytes));
            }

            if (startIndex < 0 || startIndex > bytes.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(startIndex));
            }

            int size = Marshal.SizeOf(typeof(T));

            if (size > bytes.Length - startIndex)
            {
                return default(T);
            }

            IntPtr buffer = Marshal.AllocHGlobal(size);

            try
            {
                Marshal.Copy(bytes, startIndex, buffer, size);
                return (T)Marshal.PtrToStructure(buffer, typeof(T));
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>
        /// 将结构转换为字节数组
        /// </summary>
        /// <param name="structObj">结构对象</param>
        /// <returns>字节数组</returns>
        public static byte[] StructToBytes<T>(T structObj) where T : struct
        {
            int size = Marshal.SizeOf(typeof(T));
            byte[] bytes = new byte[size];
            IntPtr structPtr = Marshal.AllocHGlobal(size);

            try
            {
                Marshal.StructureToPtr(structObj, structPtr, false);
                try
                {
                    Marshal.Copy(structPtr, bytes, 0, size);
                }
                finally
                {
                    Marshal.DestroyStructure(structPtr, typeof(T));
                }
            }
            finally
            {
                Marshal.FreeHGlobal(structPtr);
            }

            return bytes;
        }

        /// <summary>
        /// 将同类型结构体集合按声明顺序拼接为连续字节数组。
        /// </summary>
        /// <typeparam name="T">结构体类型。</typeparam>
        /// <param name="collection">结构体集合，顺序即输出顺序。</param>
        /// <returns>长度为「单个结构体大小 × 元素个数」的字节数组；空集合返回空数组。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="collection"/> 为 null</exception>
        public static byte[] StructsToBytes<T>(IList<T> collection) where T : struct
        {
            if (collection == null)
            {
                throw new ArgumentNullException(nameof(collection));
            }

            int count = collection.Count;
            if (count == 0)
            {
                return new byte[0];
            }

            int size = Marshal.SizeOf(typeof(T));
            int totalSize = size * count;
            byte[] array = new byte[totalSize];

            IntPtr ptr = Marshal.AllocHGlobal(size);

            try
            {
                for (int i = 0; i < count; i++)
                {
                    T item = collection[i];
                    Marshal.StructureToPtr(item, ptr, false);
                    try
                    {
                        Marshal.Copy(ptr, array, i * size, size);
                    }
                    finally
                    {
                        Marshal.DestroyStructure(ptr, typeof(T));
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }

            return array;
        }

        #endregion 结构体与字节互转 (Marshal)


        #region 数据转换

        /// <summary>
        /// 以 4 字节为一组反转组内字节顺序，用于 32 位字的端序互换。
        /// </summary>
        /// <param name="source">源数据。</param>
        /// <param name="length">参与转换的字节数；≤0 表示整个数组。</param>
        /// <param name="inPlace">true 直接修改 source 并返回同一实例；false 返回新数组。</param>
        /// <param name="reverseTail">true 时对末尾不足 4 字节的部分整体反转。</param>
        /// <returns>转换后的数组。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> 为 null</exception>
        public static byte[] SwapByteOrderPer4Bytes(byte[] source, int length = 0, bool inPlace = true, bool reverseTail = false)
        {
            if (source == null) throw new ArgumentNullException("source");

            int effectiveLen = length <= 0 ? source.Length : Math.Min(length, source.Length);
            byte[] target = inPlace ? source : (byte[])source.Clone();
            unsafe
            {
                fixed (byte* p = target)
                {
                    uint* pU32 = (uint*)p;
                    int countU32 = effectiveLen >> 2;

                    for (int i = 0; i < countU32; i++)
                    {
                        uint raw = pU32[i];
                        pU32[i] = (raw << 24) | ((raw & 0xFF00) << 8)
                                | ((raw >> 8) & 0xFF00) | (raw >> 24);
                    }
                }
            }

            int tailLen = effectiveLen & 3;
            if (tailLen > 0 && reverseTail)
            {
                int tailStart = effectiveLen - tailLen;
                Array.Reverse(target, tailStart, tailLen);
            }

            return target;
        }

        /// <summary>
        /// 二进制字符串转换成十六进制字符串
        /// </summary>
        /// <param name="dataBinary">二进制字符串</param>
        /// <returns></returns>
        public static string BinaryToHexString(string dataBinary)
        {
            if (string.IsNullOrEmpty(dataBinary)) return "";

            // 预估长度，减少 StringBuilder 扩容次数
            StringBuilder sb = new StringBuilder(dataBinary.Length / 4);

            for (int i = 0; i < dataBinary.Length; i += 8)
            {
                // 防止最后不足8位越界
                if (i + 8 > dataBinary.Length) break;

                string strByte = dataBinary.Substring(i, 8);
                int iValue = Convert.ToInt32(strByte, 2);
                sb.Append(iValue.ToString("X2")); // 使用格式化字符串替代手动补0
            }
            return sb.ToString();
        }

        /// <summary>
        /// 十六进制字符串转换成二进制字符串。解析规则与 <see cref="HexToBytes"/> 一致（统一清洗规则：
        /// 忽略空白与连字符、允许 0x/0X 前缀），奇数位时左补 0，非法输入返回空串。
        /// </summary>
        /// <param name="dataHex">16进制字符串</param>
        /// <returns></returns>
        public static string HexToBinaryString(string dataHex)
        {
            string normalized;
            if (!TryNormalizeHex(dataHex, out normalized)) return "";

            if (normalized.Length % 2 != 0)
            {
                normalized = "0" + normalized;
            }

            StringBuilder sb = new StringBuilder(normalized.Length * 4);

            for (int i = 0; i < normalized.Length; i += 2)
            {
                int iValue = Convert.ToInt32(normalized.Substring(i, 2), 16);
                sb.Append(Convert.ToString(iValue, 2).PadLeft(8, '0'));
            }
            return sb.ToString();
        }

        /// <summary>
        /// 将整数格式化为大写十六进制字符串。
        /// </summary>
        /// <param name="value">待格式化的整数。</param>
        /// <param name="minDigits">最小输出宽度，不足时左侧补 0，默认 2。</param>
        /// <returns>大写十六进制字符串；实际位数超过宽度时按原位数输出，负数按补码输出。</returns>
        public static string ToHexString(int value, int minDigits = 2)
        {
            return value.ToString($"X{minDigits}");
        }

        /// <summary>
        /// 将十六进制字符串解析为字节数组。采用统一清洗规则（与 <see cref="IsHexSequence"/> 一致）：
        /// 忽略所有空白字符与连字符“-”，允许 "0x"/"0X" 前缀，
        /// 有效位数为奇数时在有效内容前补 0。
        /// </summary>
        /// <param name="hex">十六进制字符串。</param>
        /// <returns>解析出的字节数组；空输入、仅前缀或含非法字符时返回空数组。</returns>
        public static byte[] HexToBytes(string hex)
        {
            string normalized;
            if (!TryNormalizeHex(hex, out normalized))
            {
                return new byte[0];
            }

            if (normalized.Length % 2 != 0)
            {
                normalized = "0" + normalized;
            }

            byte[] buff = new byte[normalized.Length / 2];
            for (int i = 0; i < normalized.Length; i += 2)
            {
                buff[i / 2] = Convert.ToByte(normalized.Substring(i, 2), 16);
            }

            return buff;
        }

        /// <summary>
        /// 将十六进制字符串按 ASCII 解码为文本，每两个十六进制字符对应一个字节。
        /// </summary>
        /// <param name="hex">十六进制字符串，解析规则同 <see cref="HexToBytes"/>。</param>
        /// <returns>ASCII 解码结果；0x80 及以上的字节解码为 '?'。</returns>
        public static string HexToAsciiString(string hex)
        {
            byte[] buff = HexToBytes(hex);
            string result = Encoding.ASCII.GetString(buff);
            return result;
        }

        /// <summary>
        /// 将有符号 16 位整数按大端字节序打包为 2 字节，0x0005 → 00 05。
        /// </summary>
        /// <param name="value">待打包的整数。</param>
        /// <returns>长度固定为 2 的字节数组，高位在前。</returns>
        public static byte[] ToBigEndianBytes(this short value)
        {
            byte[] array = new byte[2];
            array[0] = (byte)(value >> 8);
            array[1] = (byte)value;
            return array;
        }

        /// <summary>
        /// 将有符号 32 位整数按大端字节序打包为 4 字节，0x00000005 → 00 00 00 05。
        /// </summary>
        /// <param name="value">待打包的整数。</param>
        /// <returns>长度固定为 4 的字节数组，高位在前。</returns>
        public static byte[] ToBigEndianBytes(this int value)
        {
            byte[] array = new byte[4];
            array[0] = (byte)(value >> 24);
            array[1] = (byte)(value >> 16);
            array[2] = (byte)(value >> 8);
            array[3] = (byte)value;
            return array;
        }

        /// <summary>
        /// 将有符号 64 位整数按大端字节序打包为指定字节数，高位在前。
        /// </summary>
        /// <param name="value">待打包的整数。</param>
        /// <param name="byteCount">输出字节数，取值 1 至 8，默认 8。</param>
        /// <returns>长度为 byteCount 的字节数组；超出该宽度的位被截断。</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="byteCount"/> 不在 1 至 8 范围内</exception>
        public static byte[] ToBigEndianBytes(this long value, int byteCount = 8)
        {
            if (byteCount < 1 || byteCount > 8)
            {
                throw new ArgumentOutOfRangeException(nameof(byteCount), "输出字节数取值范围 1 至 8");
            }

            byte[] array = new byte[byteCount];
            for (int i = 0; i < byteCount; i++)
            {
                int shift = (byteCount - i - 1) * 8;
                array[i] = (byte)(value >> shift);
            }

            return array;
        }

        /// <summary>
        /// 截取字节数组的指定区间，返回新数组，不修改源数组。
        /// </summary>
        /// <param name="source">源数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度。</param>
        /// <param name="length">截取字节数，取值 0 至「数组长度 − offset」。</param>
        /// <returns>截取所得的新数组；length 为 0 时返回空数组。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException">offset 或 length 越界</exception>
        public static byte[] Slice(this byte[] source, int offset, int length)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (offset < 0 || offset > source.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset), "起始下标须在 0 至数组长度之间");
            }

            if (length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "截取长度不能为负");
            }

            if (offset + length > source.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "起始下标加截取长度超出数组长度");
            }

            if (length == 0)
            {
                return new byte[0];
            }

            byte[] destination = new byte[length];
            Buffer.BlockCopy(source, offset, destination, 0, length);
            return destination;
        }

        /// <summary>
        /// 截取一维数组的指定区间，返回同元素类型的新数组，不修改源数组。
        /// </summary>
        /// <typeparam name="T">数组元素类型。</typeparam>
        /// <param name="source">源数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度。</param>
        /// <param name="length">截取元素个数，取值 0 至「数组长度 − offset」。</param>
        /// <returns>截取所得的新数组；length 为 0 时返回空数组。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="source"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException">offset 或 length 越界</exception>
        public static T[] Slice<T>(this T[] source, int offset, int length)
        {
            if (source == null)
            {
                throw new ArgumentNullException(nameof(source));
            }

            if (offset < 0 || offset > source.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset), "起始下标须在 0 至数组长度之间");
            }

            if (length < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "截取长度不能为负");
            }

            if (offset + length > source.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "起始下标加截取长度超出数组长度");
            }

            T[] destination = new T[length];
            Array.Copy(source, offset, destination, 0, length);
            return destination;
        }

        #region Byte[]操作

        /// <summary>
        /// 将字节格式化为两位大写十六进制字符串。
        /// </summary>
        /// <param name="value">待格式化的字节。</param>
        /// <returns>固定两位大写十六进制字符串，例如 0x0A → "0A"。</returns>
        public static string ToHexString(this byte value)
        {
            return value.ToString("X2");
        }

        /// <summary>
        /// 将字节序列拼接为十六进制字符串，每个字节固定两位大写。
        /// </summary>
        /// <param name="values">字节序列，null 视为空序列。</param>
        /// <param name="separator">字节之间的分隔符，为空时直接拼接。</param>
        /// <returns>拼接后的十六进制字符串；空序列返回空串。</returns>
        public static string ToHexString(this IEnumerable<byte> values, string separator = "")
        {
            if (values == null)
                return string.Empty;

            StringBuilder sb = new StringBuilder();
            bool isFirst = true;
            foreach (byte b in values)
            {
                if (!isFirst && !string.IsNullOrEmpty(separator))
                {
                    sb.Append(separator);
                }
                sb.AppendFormat("{0:X2}", b);
                isFirst = false;
            }

            return sb.ToString();
        }

        /// <summary>
        /// 从指定偏移按大端字节序读取 16 位有符号整数；可用字节不足 2 个时按实际长度换算。
        /// </summary>
        /// <param name="data">源字节数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度减 1。</param>
        /// <returns>读取结果。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 为负或不小于数组长度</exception>
        public static short ReadBigEndianInt16(this byte[] data, int offset = 0)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (offset < 0 || offset >= data.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            int length = data.Length - offset > 2 ? 2 : data.Length - offset;
            int result = 0;

            for (int i = 0; i < length; i++)
            {
                result = result | (data[i + offset] << ((length - i - 1) * 8));
            }

            return (short)result;
        }

        /// <summary>
        /// 从指定偏移按大端字节序读取 32 位有符号整数；可用字节不足 4 个时按实际长度换算。
        /// </summary>
        /// <param name="data">源字节数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度减 1。</param>
        /// <returns>读取结果。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 为负或不小于数组长度</exception>
        public static int ReadBigEndianInt32(this byte[] data, int offset = 0)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (offset < 0 || offset >= data.Length)
                throw new ArgumentOutOfRangeException(nameof(offset));

            int length = data.Length - offset > 4 ? 4 : data.Length - offset;

            int result = 0;

            for (int i = 0; i < length; i++)
            {
                byte dValue = data[i + offset];
                result = result | (dValue << ((length - i - 1) * 8));
            }

            return result;
        }

        /// <summary>
        /// 从指定偏移按大端字节序读取 64 位有符号整数；可用字节不足 8 个时按实际长度换算。
        /// </summary>
        /// <param name="data">源字节数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度减 1。</param>
        /// <returns>读取结果。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 为负或不小于数组长度</exception>
        public static long ReadBigEndianInt64(this byte[] data, int offset = 0)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (offset < 0 || offset >= data.Length)
                throw new ArgumentOutOfRangeException(nameof(offset));

            int length = data.Length - offset > 8 ? 8 : data.Length - offset;

            long result = 0;

            for (int i = 0; i < length; i++)
            {
                long dValue = data[i + offset];
                result = result | (dValue << ((length - i - 1) * 8));
            }

            return result;
        }

        /// <summary>
        /// 从指定偏移按大端字节序读取 64 位无符号整数；可用字节不足 8 个时按实际长度换算。
        /// </summary>
        /// <param name="data">源字节数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度减 1。</param>
        /// <returns>读取结果。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 为负或不小于数组长度</exception>
        public static ulong ReadBigEndianUInt64(this byte[] data, int offset = 0)
        {
            return (ulong)data.ReadBigEndianInt64(offset);
        }

        /// <summary>
        /// 从指定偏移按大端字节序读取指定字节数并转换为 32 位有符号整数。
        /// </summary>
        /// <param name="data">源字节数组。</param>
        /// <param name="offset">起始下标，取值 0 至数组长度。</param>
        /// <param name="length">读取字节数，取值 1 至 4。</param>
        /// <returns>读取结果。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException">offset 或 length 越界，或 length 大于 4</exception>
        public static int ReadBigEndianInt32(this byte[] data, int offset, int length)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (offset < 0 || length < 1 || length > 4 || offset + length > data.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(length), "length 取值 1 至 4，且起始下标加长度不能超过数组长度");
            }

            int result = 0;

            for (int i = 0; i < length; i++)
            {
                byte dValue = data[i + offset];
                result = result | (dValue << ((length - i - 1) * 8));
            }

            return result;
        }

        #endregion Byte[]操作

        #endregion 数据转换
    }
}
