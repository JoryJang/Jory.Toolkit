using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Jory.Common;
using Jory.Log;

// 注意：本测试命名空间故意不用 *Functions 结尾，否则标识符 Functions 会被
// 编译器解析为祖先命名空间（而非 Jory.Common.Functions 类）。
namespace Jory.Tests.FunctionsLib
{
    // ============================================================
    //  Jory.Common.Functions 测试套件
    //  目标框架：.NET Framework 4.5
    //  说明：自包含轻量测试框架，无需第三方依赖。
    //        覆盖字符串校验、数据转换、结构体 Marshal 互转、
    //        集合工具、XML 序列化、文件操作等纯函数与 IO 方法。
    //        串口 / WPF UI 线程 / 可视化树查找依赖运行环境，暂不覆盖。
    // ============================================================

    // ------------------------------------------------------------
    //  测试用类型（顶级，满足 XmlSerializer 公共可见性要求）
    // ------------------------------------------------------------

    // 用于 Marshal 互转测试（Pack=1 避免 padding，size=6）
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct TestStruct
    {
        public int X;
        public short Y;
    }

    // 用于 XML 序列化测试
    public class XmlSample
    {
        public string Name;
        public int Age;
        public XmlSample() { }
        public XmlSample(string n, int a) { Name = n; Age = a; }
    }

    internal static class Program
    {
        private static int s_passed;
        private static int s_failed;

        private static void Main()
        {
            Jory.Log.NLogger.Init("Tests", useAsyncFile: false);
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }
            Console.WriteLine("================ Jory.Common.Functions 测试套件 ================");
            Log.NLogger.WriteDebug("================ Jory.Common.Functions 测试套件1 ================");
            Log.NLogger.WriteInfo("================ Jory.Common.Functions 测试套件2 ================"); 
          
            var t2 = StopwatchHelper.Execute(TestBinaryHexRoundtrip);
            var t1 = StopwatchHelper.Measure(TestBinaryHexRoundtrip);

            Console.WriteLine($"测试时间 - Measure: {t1} ms, Execute: {t2} ms");

            // ---- 字符串与字符校验 ----
            Run("01. IsAllDigits", TestIsAllDigits);
            Run("02. IsAllLetters", TestIsAllLetters);
            Run("03. IsAlphanumeric", TestIsAlphanumeric);
            Run("04. IsIPv4Address", TestIsIPv4Address);
            Run("05. IsMacAddress", TestIsMacAddress);
            Run("06. IsHexDigit", TestIsHexDigit);
            Run("07. IsHexSequence", TestIsHexSequence);
            Run("08. Reverse", TestReverse);
            Run("09. RemoveWhitespace", TestRemoveWhitespace);

            // ---- 数据转换 ----
            Run("10. BinaryToHexString", TestBinaryToHexString);
            Run("11. HexToBinaryString", TestHexToBinaryString);
            Run("12. BinaryToHex 往返对称", TestBinaryHexRoundtrip);
            Run("13. ToHexString(int,int)", TestToHexString);
            Run("14. HexToBytes", TestHexToBytes);
            Run("15. HexToAsciiString", TestHexToAsciiString);
            Run("16. ToBigEndianBytes(short)", TestToBigEndianBytesShort);
            Run("17. ToBigEndianBytes(int)", TestToBigEndianBytesInt);
            Run("18. ToBigEndianBytes(long,byteCount)", TestToBigEndianBytesLong);
            Run("19. Slice(byte[])", TestSliceByte);
            Run("20. ToHexString(byte)", TestToHexStringSingle);
            Run("21. ToHexString(集合+分隔符)", TestToHexStringCollection);
            Run("22. ReadBigEndianInt16", TestReadBigEndianInt16);
            Run("23. ReadBigEndianInt32", TestReadBigEndianInt32);
            Run("24. ReadBigEndianInt64", TestReadBigEndianInt64);
            Run("25. ReadBigEndianUInt64", TestReadBigEndianUInt64);
            Run("26. ReadBigEndianInt32(区间长度)", TestReadBigEndianInt32Range);
            Run("27. SwapByteOrderPer4Bytes(4字节翻转)", TestSwapByteOrderBasic);
            Run("28. SwapByteOrderPer4Bytes(inPlace/尾部/null)", TestSwapByteOrderOptions);

            // ---- 结构体 Marshal 互转 ----
            Run("29. StructToBytes/BytesToStruct 往返", TestStructRoundtrip);
            Run("30. StructsToBytes", TestStructsToBytes);
            Run("31. BytesToStruct 长度不足返回 default", TestBytesToStructTooShort);

            // ---- 集合工具 ----
            Run("32. ToObservableCollection", TestToObservableCollection);

            // ---- XML 序列化 ----
            Run("33. SerializeToXml/DeserializeFromXml 往返", TestXmlRoundtrip);
            Run("34. DeserializeFromXml 文件不存在返回 default", TestDeserializeFromXmlMissing);

            // ---- 文件操作 ----
            Run("35. EnsureDirectory", TestEnsureDirectory);
            Run("36. EnsureFile", TestEnsureFile);

            // ---- 参数校验与静默失败修复的边界回归 ----
            Run("37. 正则边界（尾部换行/混合分隔符）", TestRegexBoundaries);
            Run("38. ToBigEndianBytes(long) 长度校验", TestToBigEndianBytesLongRange);
            Run("39. ReadBigEndianInt16 参数校验", TestReadBigEndianInt16Validation);
            Run("40. BytesToStruct 参数校验", TestBytesToStructValidation);
            Run("41. SerializeToXml 相对路径", TestSerializeToXmlRelativePath);
            Run("42. InvokeAsyncOnUiThread 无 Application", TestUiDispatchWithoutApplication);
            Run("43. Struct 互转重复调用", TestStructMarshalRepeated);

            Console.WriteLine();
            Console.WriteLine("================================================================");
            Console.ForegroundColor = s_failed == 0 ? ConsoleColor.Green : ConsoleColor.Red;
            Console.WriteLine("  通过: {0}    失败: {1}    总计: {2}", s_passed, s_failed, s_passed + s_failed);
            Console.ResetColor();
            Console.WriteLine("================================================================");

            NLogger.WriteInfo("  通过: {0}    失败: {1}    总计: {2}", s_passed, s_failed, s_passed + s_failed);

            NLogger.WriteInfo("测试完成。");

            //NLogger.WriteError("测试没通过。");

            if (s_failed > 0) Environment.ExitCode = 1;
        }

        // ------------------------------------------------------------
        //  轻量测试框架
        // ------------------------------------------------------------
        private static void Run(string name, Action test)
        {
            try
            {
                test();
                s_passed++;
                Console.ForegroundColor = ConsoleColor.Green;
                Console.Write("  [PASS] ");
                Console.ResetColor();
                Console.WriteLine(name);
            }
            catch (Exception ex)
            {
                s_failed++;
                Console.ForegroundColor = ConsoleColor.Red;
                Console.Write("  [FAIL] ");
                Console.ResetColor();
                Console.WriteLine(name);
                Console.ForegroundColor = ConsoleColor.DarkRed;
                Console.WriteLine("         -> " + (ex is AssertionException ? ex.Message : ex.GetType().Name + ": " + ex.Message));
                Console.ResetColor();
            }
        }

        private static void IsTrue(bool condition, string message = null)
        {
            if (!condition) throw new AssertionException(message ?? "期望 true，实际 false");
        }

        private static void IsFalse(bool condition, string message = null)
        {
            if (condition) throw new AssertionException(message ?? "期望 false，实际 true");
        }

        private static void AreEqual<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new AssertionException(string.Format("期望 <{0}>，实际 <{1}>。{2}", expected, actual, message ?? string.Empty).TrimEnd());
        }

        private static void IsNotNull(object obj, string message = null)
        {
            if (obj == null) throw new AssertionException(message ?? "期望非 null");
        }

        private static void IsNull(object obj, string message = null)
        {
            if (obj != null) throw new AssertionException(message ?? "期望 null");
        }

        private static void Throws<TException>(Action action, string message = null) where TException : Exception
        {
            try { action(); }
            catch (TException) { return; }
            catch (Exception ex)
            {
                throw new AssertionException(string.Format("期望抛 {0}，实际抛 {1}: {2}",
                    typeof(TException).Name, ex.GetType().Name, ex.Message));
            }
            throw new AssertionException(message ?? string.Format("期望抛 {0}，但未抛异常", typeof(TException).Name));
        }

        private sealed class AssertionException : Exception
        {
            public AssertionException(string msg) : base(msg) { }
        }

        // 测试用类型（TestStruct / XmlSample）已移至命名空间顶级，
        // 以满足 XmlSerializer 对公共可见性的要求。

        // ============================================================
        //  字符串与字符校验
        // ============================================================

        private static void TestIsAllDigits()
        {
            IsTrue(Functions.IsAllDigits("12345"));
            IsTrue(Functions.IsAllDigits("0"));
            IsFalse(Functions.IsAllDigits("12a45"));
            IsFalse(Functions.IsAllDigits(""));
            IsFalse(Functions.IsAllDigits(null));
        }

        private static void TestIsAllLetters()
        {
            IsTrue(Functions.IsAllLetters("Hello"));
            IsFalse(Functions.IsAllLetters("Hello1"));
            IsFalse(Functions.IsAllLetters(""));
        }

        private static void TestIsAlphanumeric()
        {
            IsTrue(Functions.IsAlphanumeric("Abc123"));
            IsTrue(Functions.IsAlphanumeric("XYZ"));
            IsTrue(Functions.IsAlphanumeric("456"));
            IsFalse(Functions.IsAlphanumeric("Abc-123"));
            IsFalse(Functions.IsAlphanumeric("a b"));
        }

        private static void TestIsIPv4Address()
        {
            IsTrue(Functions.IsIPv4Address("192.168.1.1"));
            IsTrue(Functions.IsIPv4Address("0.0.0.0"));
            IsTrue(Functions.IsIPv4Address("255.255.255.255"));
            IsTrue(Functions.IsIPv4Address("10.0.0.1"));
            IsFalse(Functions.IsIPv4Address("256.1.1.1"));
            IsFalse(Functions.IsIPv4Address("1.2.3"));
            IsFalse(Functions.IsIPv4Address("abc.def.ghi.jkl"));
            IsFalse(Functions.IsIPv4Address(""));
            IsFalse(Functions.IsIPv4Address(null));
        }

        private static void TestIsMacAddress()
        {
            IsTrue(Functions.IsMacAddress("00:1A:2B:3C:4D:5E"));
            IsTrue(Functions.IsMacAddress("00-1A-2B-3C-4D-5E"));
            IsTrue(Functions.IsMacAddress("00.1A.2B.3C.4D.5E"));
            // 无分隔符不匹配正则（正则要求每段后跟 :/.- 分隔符）
            IsFalse(Functions.IsMacAddress("aabbccddeeff"));
            IsFalse(Functions.IsMacAddress("00:1A:2B:3C:4D"));    // 少一段
            IsFalse(Functions.IsMacAddress("GG:1A:2B:3C:4D:5E")); // 非hex
            IsFalse(Functions.IsMacAddress(""));
            IsFalse(Functions.IsMacAddress(null));
        }

        private static void TestIsHexDigit()
        {
            IsTrue(Functions.IsHexDigit('0'));
            IsTrue(Functions.IsHexDigit('9'));
            IsTrue(Functions.IsHexDigit('A'));
            IsTrue(Functions.IsHexDigit('f'));
            IsFalse(Functions.IsHexDigit('g'));
            IsFalse(Functions.IsHexDigit('G'));
            IsFalse(Functions.IsHexDigit(' '));
        }

        private static void TestIsHexSequence()
        {
            IsTrue(Functions.IsHexSequence("0123456789ABCDEF"));
            IsTrue(Functions.IsHexSequence("abcdef"));
            IsTrue(Functions.IsHexSequence("0x1F"));
            IsFalse(Functions.IsHexSequence("GGGG"));
        }

        private static void TestReverse()
        {
            AreEqual("cba", Functions.Reverse("abc"));
            AreEqual("", Functions.Reverse(""));
            AreEqual("A", Functions.Reverse("A"));
            AreEqual("界世好你", Functions.Reverse("你好世界"));
            AreEqual("54321", Functions.Reverse("12345"));
        }

        private static void TestRemoveWhitespace()
        {
            AreEqual("HelloWorld", "Hello World".RemoveWhitespace());
            AreEqual("abc", "  a b c ".RemoveWhitespace());
            AreEqual("abc", "ab\tc".RemoveWhitespace());   // 制表符属于空白，被去除
            AreEqual("", "   ".RemoveWhitespace());
            AreEqual("", "".RemoveWhitespace());
            // null 安全
            string n = null;
            IsNull(n.RemoveWhitespace());
        }

        // ============================================================
        //  数据转换
        // ============================================================

        private static void TestBinaryToHexString()
        {
            // 'A' = 0x41 = 01000001
            AreEqual("41", Functions.BinaryToHexString("01000001"));
            // "AB" = 0x4142
            AreEqual("4142", Functions.BinaryToHexString("0100000101000010"));
            // 不足8位的尾部被忽略
            AreEqual("41", Functions.BinaryToHexString("0100000101"));
            AreEqual("", Functions.BinaryToHexString(""));
            AreEqual("", Functions.BinaryToHexString(null));
        }

        private static void TestHexToBinaryString()
        {
            AreEqual("01000001", Functions.HexToBinaryString("41"));
            AreEqual("0100000101000010", Functions.HexToBinaryString("4142"));
            // 含空格/减号先去除
            AreEqual("01000001", Functions.HexToBinaryString("4 1"));
            AreEqual("01000001", Functions.HexToBinaryString("4-1"));
            AreEqual("", Functions.HexToBinaryString(""));
        }

        private static void TestBinaryHexRoundtrip()
        {
            string bin = "010000010100001001000011";   // "ABC"
            string hex = Functions.BinaryToHexString(bin);
            string back = Functions.HexToBinaryString(hex);
            AreEqual(bin, back, "二进制->16进制->二进制应往返一致");
        }

        private static void TestToHexString()
        {
            AreEqual("FF", Functions.ToHexString(255, 2));
            AreEqual("00FF", Functions.ToHexString(255, 4));
            AreEqual("00", Functions.ToHexString(0, 2));
            AreEqual("0A", Functions.ToHexString(10, 2));
        }

        private static void TestHexToBytes()
        {
            CollectionEquals(new byte[] { 0x48, 0x65, 0x6C, 0x6C, 0x6F },
                Functions.HexToBytes("48656C6C6F"));
            // 含空格减号
            CollectionEquals(new byte[] { 0x48, 0x65 },
                Functions.HexToBytes("48 65"));
            // 奇数长度补前导0
            CollectionEquals(new byte[] { 0x0F }, Functions.HexToBytes("F"));
            // 非法返回空
            AreEqual(0, Functions.HexToBytes("GG").Length);
            // 空串返回空
            AreEqual(0, Functions.HexToBytes("").Length);
        }

        private static void TestHexToAsciiString()
        {
            AreEqual("Hello", Functions.HexToAsciiString("48656C6C6F"));
            AreEqual("A", Functions.HexToAsciiString("41"));
        }

        private static void TestToBigEndianBytesShort()
        {
            CollectionEquals(new byte[] { 0x12, 0x34 }, Functions.ToBigEndianBytes((short)0x1234));
            CollectionEquals(new byte[] { 0xFF, 0xFF }, Functions.ToBigEndianBytes((short)-1));
            CollectionEquals(new byte[] { 0x00, 0x00 }, Functions.ToBigEndianBytes((short)0));
        }

        private static void TestToBigEndianBytesInt()
        {
            CollectionEquals(new byte[] { 0x12, 0x34, 0x56, 0x78 }, Functions.ToBigEndianBytes(0x12345678));
            CollectionEquals(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, Functions.ToBigEndianBytes(-1));
        }

        private static void TestToBigEndianBytesLong()
        {
            // 默认8字节
            CollectionEquals(
                new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0 },
                Functions.ToBigEndianBytes(0x123456789ABCDEF0));
            // 指定 length=4，取低4字节
            CollectionEquals(
                new byte[] { 0x9A, 0xBC, 0xDE, 0xF0 },
                Functions.ToBigEndianBytes(0x123456789ABCDEF0, 4));
            // length=2
            CollectionEquals(new byte[] { 0xDE, 0xF0 }, Functions.ToBigEndianBytes(0x123456789ABCDEF0, 2));
        }

        private static void TestSliceByte()
        {
            byte[] src = { 0x01, 0x02, 0x03, 0x04, 0x05 };
            CollectionEquals(new byte[] { 0x02, 0x03 }, src.Slice(1, 2));
            CollectionEquals(new byte[] { 0x05 }, src.Slice(4, 1));
            Throws<ArgumentOutOfRangeException>(() => src.Slice(5, 1), "起始点越界应抛异常");
            Throws<ArgumentOutOfRangeException>(() => src.Slice(3, 3), "起始+长度越界应抛异常");
        }

        private static void TestToHexStringSingle()
        {
            AreEqual("AB", ((byte)0xAB).ToHexString());
            AreEqual("00", ((byte)0).ToHexString());
            AreEqual("FF", ((byte)0xFF).ToHexString());
        }

        private static void TestToHexStringCollection()
        {
            byte[] arr = { 0x48, 0x65, 0x6C };
            AreEqual("48656C", arr.ToHexString());
            AreEqual("48-65-6C", arr.ToHexString("-"));
            AreEqual("48 65 6C", arr.ToHexString(" "));
            // 空集合
            AreEqual("", new byte[0].ToHexString());
        }

        private static void TestReadBigEndianInt16()
        {
            AreEqual((short)0x1234, new byte[] { 0x12, 0x34 }.ReadBigEndianInt16());
            AreEqual((short)0x1234, new byte[] { 0x00, 0x12, 0x34 }.ReadBigEndianInt16(1));
            // 单字节
            AreEqual((short)0x12, new byte[] { 0x12 }.ReadBigEndianInt16());
            // 负数
            AreEqual((short)-1, new byte[] { 0xFF, 0xFF }.ReadBigEndianInt16());
        }

        private static void TestReadBigEndianInt32()
        {
            AreEqual(0x12345678, new byte[] { 0x12, 0x34, 0x56, 0x78 }.ReadBigEndianInt32());
            // 不足4字节取实际
            AreEqual(0x1234, new byte[] { 0x12, 0x34 }.ReadBigEndianInt32());
            // 带 startIndex
            AreEqual(0x345678, new byte[] { 0x12, 0x34, 0x56, 0x78 }.ReadBigEndianInt32(1));
            // null
            Throws<ArgumentNullException>(() => ((byte[])null).ReadBigEndianInt32());
            // 越界 startIndex
            Throws<ArgumentOutOfRangeException>(() => new byte[] { 0x01 }.ReadBigEndianInt32(5));
        }

        private static void TestReadBigEndianInt64()
        {
            AreEqual(0x123456789ABCDEF0L,
                new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0 }.ReadBigEndianInt64());
            // 不足8字节
            AreEqual(0x1234L, new byte[] { 0x12, 0x34 }.ReadBigEndianInt64());
            Throws<ArgumentNullException>(() => ((byte[])null).ReadBigEndianInt64());
        }

        private static void TestReadBigEndianUInt64()
        {
            AreEqual(0x123456789ABCDEF0UL,
                new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0 }.ReadBigEndianUInt64());
            // 最高位为1（对应 long.MinValue），转 ulong 应为大正数
            AreEqual(0x8000000000000000UL,
                new byte[] { 0x80, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 }.ReadBigEndianUInt64());
        }

        private static void TestReadBigEndianInt32Range()
        {
            AreEqual(0x1234, new byte[] { 0x12, 0x34, 0x56 }.ReadBigEndianInt32(0, 2));
            AreEqual(0x3456, new byte[] { 0x12, 0x34, 0x56 }.ReadBigEndianInt32(1, 2));
            AreEqual(0x56, new byte[] { 0x12, 0x34, 0x56 }.ReadBigEndianInt32(2, 1));
            // length>4 抛异常
            Throws<ArgumentOutOfRangeException>(() => new byte[] { 1, 2, 3, 4, 5 }.ReadBigEndianInt32(0, 5));
            // 越界
            Throws<ArgumentOutOfRangeException>(() => new byte[] { 1, 2 }.ReadBigEndianInt32(0, 3));
        }

        private static void TestSwapByteOrderBasic()
        {
            // 4字节翻转
            CollectionEquals(new byte[] { 0x78, 0x56, 0x34, 0x12 },
                Functions.SwapByteOrderPer4Bytes(new byte[] { 0x12, 0x34, 0x56, 0x78 }));
            // 8字节 = 两组4字节各翻转
            CollectionEquals(new byte[] { 0x44, 0x33, 0x22, 0x11, 0x88, 0x77, 0x66, 0x55 },
                Functions.SwapByteOrderPer4Bytes(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88 }));
        }

        private static void TestSwapByteOrderOptions()
        {
            byte[] src = { 0x11, 0x22, 0x33, 0x44 };
            // inPlace=false 返回新数组，原数组不变
            byte[] result = Functions.SwapByteOrderPer4Bytes(src, 0, false);
            CollectionEquals(new byte[] { 0x44, 0x33, 0x22, 0x11 }, result);
            CollectionEquals(new byte[] { 0x11, 0x22, 0x33, 0x44 }, src, "inPlace=false 不应修改原数组");

            // reverseTail：尾部非4倍数部分反转
            byte[] src2 = { 0x11, 0x22, 0x33, 0x44, 0x55, 0x66 };
            byte[] r2 = Functions.SwapByteOrderPer4Bytes(src2, 0, false, true);
            // 前4字节翻转 -> 44 33 22 11；尾部2字节反转 -> 66 55
            CollectionEquals(new byte[] { 0x44, 0x33, 0x22, 0x11, 0x66, 0x55 }, r2);

            // length 限制
            byte[] r3 = Functions.SwapByteOrderPer4Bytes(new byte[] { 0x11, 0x22, 0x33, 0x44, 0x99 }, 4, false);
            // 只翻转前4字节，第5字节不变
            CollectionEquals(new byte[] { 0x44, 0x33, 0x22, 0x11, 0x99 }, r3);

            // null 抛异常
            Throws<ArgumentNullException>(() => Functions.SwapByteOrderPer4Bytes(null));
        }

        // ============================================================
        //  结构体 Marshal 互转
        // ============================================================

        private static void TestStructRoundtrip()
        {
            var s = new TestStruct { X = 0x12345678, Y = 0x1234 };
            byte[] bytes = Functions.StructToBytes(s);
            // Pack=1: int(4) + short(2) = 6 字节
            AreEqual(6, bytes.Length);

            TestStruct back = Functions.BytesToStruct<TestStruct>(bytes);
            AreEqual(s.X, back.X);
            AreEqual(s.Y, back.Y);
        }

        private static void TestStructsToBytes()
        {
            var list = new List<TestStruct>
            {
                new TestStruct { X = 1, Y = 10 },
                new TestStruct { X = 2, Y = 20 },
                new TestStruct { X = 3, Y = 30 },
            };
            byte[] bytes = Functions.StructsToBytes(list);
            AreEqual(6 * 3, bytes.Length);   // 每个结构体6字节

            // 验证第一个结构体
            TestStruct first = Functions.BytesToStruct<TestStruct>(bytes, 0);
            AreEqual(1, first.X);
            AreEqual(10, first.Y);
            // 第三个
            TestStruct third = Functions.BytesToStruct<TestStruct>(bytes, 12);
            AreEqual(3, third.X);
            AreEqual(30, third.Y);

            // 空集合返回空数组
            AreEqual(0, Functions.StructsToBytes(new List<TestStruct>()).Length);
            // null 抛异常
            Throws<ArgumentNullException>(() => Functions.StructsToBytes((IList<TestStruct>)null));
        }

        private static void TestBytesToStructTooShort()
        {
            // 字节长度不足时返回 default(T)
            byte[] tooShort = { 0x01, 0x02 };
            TestStruct result = Functions.BytesToStruct<TestStruct>(tooShort);
            AreEqual(default(TestStruct), result);
        }

        // ============================================================
        //  集合工具
        // ============================================================

        private static void TestToObservableCollection()
        {
            var list = new List<int> { 1, 2, 3 };
            ObservableCollection<int> oc = list.ToObservableCollection();
            IsNotNull(oc);
            AreEqual(3, oc.Count);
            AreEqual(2, oc[1]);

            // null 返回空集合（非 null）
            ObservableCollection<int> empty = ((List<int>)null).ToObservableCollection();
            IsNotNull(empty);
            AreEqual(0, empty.Count);
        }

        // ============================================================
        //  XML 序列化
        // ============================================================

        private static void TestXmlRoundtrip()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "JoryTests_" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(tmpDir, "sample.xml");
            try
            {
                Functions.EnsureDirectory(tmpDir);
                var sample = new XmlSample("张三", 30);
                IsTrue(Functions.SerializeToXml(sample, path));
                IsTrue(File.Exists(path));

                var loaded = Functions.DeserializeFromXml<XmlSample>(path);
                IsNotNull(loaded);
                AreEqual("张三", loaded.Name);
                AreEqual(30, loaded.Age);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
                if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
            }
        }

        private static void TestDeserializeFromXmlMissing()
        {
            string missing = Path.Combine(Path.GetTempPath(), "not_exist_" + Guid.NewGuid().ToString("N") + ".xml");
            var result = Functions.DeserializeFromXml<XmlSample>(missing);
            IsNull(result, "文件不存在应返回 default(null)");
        }

        // ============================================================
        //  文件操作
        // ============================================================

        private static void TestEnsureDirectory()
        {
            string dir = Path.Combine(Path.GetTempPath(), "JoryDirTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                IsFalse(Directory.Exists(dir));
                IsTrue(Functions.EnsureDirectory(dir));
                IsTrue(Directory.Exists(dir));
                // 重复创建不报错
                IsTrue(Functions.EnsureDirectory(dir));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private static void TestEnsureFile()
        {
            string dir = Path.Combine(Path.GetTempPath(), "JoryFileTest_" + Guid.NewGuid().ToString("N"));
            string file = Path.Combine(dir, "new.txt");
            try
            {
                Functions.EnsureDirectory(dir);
                IsFalse(File.Exists(file));
                IsTrue(Functions.EnsureFile(file));
                IsTrue(File.Exists(file));
                // 重复创建不报错
                IsTrue(Functions.EnsureFile(file));
            }
            finally
            {
                if (File.Exists(file)) File.Delete(file);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        // ============================================================
        //  参数校验与静默失败修复的边界回归
        // ============================================================

        private static void TestRegexBoundaries()
        {
            IsFalse(Functions.IsIPv4Address("192.168.1.1\n"));
            IsTrue(Functions.IsIPv4Address("192.168.1.1"));
            IsFalse(Functions.IsMacAddress("00:1A:2B:3C:4D:5E\n"));
            IsFalse(Functions.IsMacAddress("00:1A-2B.3C:4D-5E"));
            IsTrue(Functions.IsMacAddress("00:1A:2B:3C:4D:5E"));
            IsTrue(Functions.IsMacAddress("00-1A-2B-3C-4D-5E"));
            IsTrue(Functions.IsMacAddress("00.1A.2B.3C.4D.5E"));
        }

        private static void TestToBigEndianBytesLongRange()
        {
            Throws<ArgumentOutOfRangeException>(() => Functions.ToBigEndianBytes(1L, 0));
            Throws<ArgumentOutOfRangeException>(() => Functions.ToBigEndianBytes(1L, 9));
            Throws<ArgumentOutOfRangeException>(() => Functions.ToBigEndianBytes(1L, -1));
            AreEqual(1, Functions.ToBigEndianBytes(0x12L, 1).Length);
            AreEqual(8, Functions.ToBigEndianBytes(0x12L).Length);
        }

        private static void TestReadBigEndianInt16Validation()
        {
            Throws<ArgumentNullException>(() => ((byte[])null).ReadBigEndianInt16());
            Throws<ArgumentOutOfRangeException>(() => new byte[] { 0x01 }.ReadBigEndianInt16(5));
            Throws<ArgumentOutOfRangeException>(() => new byte[] { 0x01 }.ReadBigEndianInt16(-1));
            AreEqual((short)0x12, new byte[] { 0x12 }.ReadBigEndianInt16());
            AreEqual((short)-1, new byte[] { 0xFF, 0xFF }.ReadBigEndianInt16());
        }

        private static void TestBytesToStructValidation()
        {
            Throws<ArgumentNullException>(() => Functions.BytesToStruct<TestStruct>(null));
            Throws<ArgumentOutOfRangeException>(() => Functions.BytesToStruct<TestStruct>(new byte[6], -1));
            Throws<ArgumentOutOfRangeException>(() => Functions.BytesToStruct<TestStruct>(new byte[6], 7));
            AreEqual(default(TestStruct), Functions.BytesToStruct<TestStruct>(new byte[6], 6));
        }

        private static void TestSerializeToXmlRelativePath()
        {
            string name = "JoryTests_relative_" + Guid.NewGuid().ToString("N") + ".xml";
            try
            {
                IsTrue(Functions.SerializeToXml(new XmlSample("相对路径", 7), name));
                IsTrue(File.Exists(name));
                var loaded = Functions.DeserializeFromXml<XmlSample>(name);
                IsNotNull(loaded);
                AreEqual("相对路径", loaded.Name);
            }
            finally
            {
                if (File.Exists(name)) File.Delete(name);
            }
        }

        private static void TestUiDispatchWithoutApplication()
        {
            bool invoked = false;
            Functions.InvokeAsyncOnUiThread(() => invoked = true);
            IsTrue(invoked, "无 Application 时应直接执行 action");
            Functions.InvokeOnUiThread(() => invoked = false);
            IsFalse(invoked, "同步版行为保持一致");
        }

        private static void TestStructMarshalRepeated()
        {
            var s = new TestStruct { X = 0x11223344, Y = 0x5566 };
            for (int i = 0; i < 200; i++)
            {
                byte[] bytes = Functions.StructToBytes(s);
                AreEqual(6, bytes.Length);
                AreEqual(s.X, Functions.BytesToStruct<TestStruct>(bytes).X);
            }

            var list = new List<TestStruct> { s, s, s };
            AreEqual(18, Functions.StructsToBytes(list).Length);
        }

        // ------------------------------------------------------------
        //  辅助：字节数组比较
        // ------------------------------------------------------------
        private static void CollectionEquals(byte[] expected, byte[] actual, string message = null)
        {
            if (expected == null && actual == null) return;
            if (expected == null || actual == null || expected.Length != actual.Length)
            {
                throw new AssertionException(string.Format("字节数组长度不符。期望 {0}，实际 {1}。{2}",
                    expected == null ? "null" : expected.Length.ToString(),
                    actual == null ? "null" : actual.Length.ToString(),
                    message ?? string.Empty).TrimEnd());
            }
            for (int i = 0; i < expected.Length; i++)
            {
                if (expected[i] != actual[i])
                {
                    throw new AssertionException(string.Format("字节数组第 {0} 位不符。期望 0x{1:X2}，实际 0x{2:X2}。{3}",
                        i, expected[i], actual[i], message ?? string.Empty).TrimEnd());
                }
            }
        }
    }
}
