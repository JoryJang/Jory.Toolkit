using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Jory.Common;
using Jory.ToolkitDemo.Models;

namespace Jory.ToolkitDemo.Services
{
    /// <summary>
    /// Jory.Common 工具集自检：逐项调用库内公开方法并把结果写入日志。
    /// 单项失败只记录不中断，便于一次性确认库在当前机器上的可用性。
    /// </summary>
    public sealed class CommonLibrarySelfTest
    {
        private readonly LogHub _log;
        private int _passed;
        private int _failed;

        public CommonLibrarySelfTest(LogHub log)
        {
            if (log == null) throw new ArgumentNullException(nameof(log));
            _log = log;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DemoHeader
        {
            public ushort Code;
            public uint Length;
        }

        public void Run()
        {
            _passed = 0;
            _failed = 0;

            _log.Info("自检", "===== Jory.Common 工具集自检开始 =====");

            Case("Functions 字符串校验", () =>
            {
                bool ip = Functions.IsIPv4Address("192.168.1.10");
                bool mac = Functions.IsMacAddress("00-11-22-33-44-55");
                bool hex = Functions.IsHexSequence("DEADBEEF");
                bool digit = Functions.IsAllDigits("12345");
                bool letter = Functions.IsAllLetters("abc");
                bool mix = Functions.IsAlphanumeric("a1b2");
                return Expect(ip && mac && hex && digit && letter && mix,
                    string.Format("IP={0} MAC={1} HEX={2} 数字={3} 字母={4} 混合={5}", ip, mac, hex, digit, letter, mix));
            });

            Case("Functions 字符串处理", () =>
            {
                string reversed = Functions.Reverse("ABC");
                string trimmed = " a b\tc ".RemoveWhitespace();
                return Expect(reversed == "CBA" && trimmed == "abc",
                    string.Format("Reverse={0} 去空白={1}", reversed, trimmed));
            });

            Case("Functions Hex 转换", () =>
            {
                byte[] bytes = Functions.HexToBytes("0x0A-FF 10");
                string hex = bytes.ToHexString(" ");
                string ascii = Functions.HexToAsciiString("414243");
                string binary = Functions.HexToBinaryString("0F");
                string backToHex = Functions.BinaryToHexString("00001111");
                string formatted = Functions.ToHexString(255, 4);

                return Expect(bytes.Length == 3 && bytes[0] == 0x0A && ascii == "ABC"
                              && binary == "00001111" && backToHex == "0F" && formatted == "00FF",
                    string.Format("解析={0} 回写={1} ASCII={2} 二进制={3}→{4} ToHexString={5}",
                        bytes.Length, hex, ascii, binary, backToHex, formatted));
            });

            Case("Functions 字节序打包", () =>
            {
                byte[] i16 = Functions.ToBigEndianBytes((short)0x1234);
                byte[] i32 = Functions.ToBigEndianBytes(0x01020304);
                int roundTrip = i32.ReadBigEndianInt32();
                short roundTrip16 = i16.ReadBigEndianInt16();
                byte[] slice = i32.Slice(1, 2);
                byte[] swapped = Functions.SwapByteOrderPer4Bytes((byte[])i32.Clone());

                return Expect(roundTrip == 0x01020304 && roundTrip16 == 0x1234
                              && slice.ToHexString(" ") == "02 03" && swapped.ToHexString(" ") == "04 03 02 01",
                    string.Format("I16={0} I32={1} 解析={2}/{3} 切片={4} 交换={5}",
                        i16.ToHexString(" "), i32.ToHexString(" "), roundTrip, roundTrip16,
                        slice.ToHexString(" "), swapped.ToHexString(" ")));
            });

            Case("Functions 结构体互转", () =>
            {
                var header = new DemoHeader { Code = 0x55AA, Length = 0x10 };
                byte[] raw = Functions.StructToBytes(header);
                DemoHeader back = Functions.BytesToStruct<DemoHeader>(raw);
                return Expect(back.Code == header.Code && back.Length == header.Length,
                    string.Format("{0} 字节，回读 Code=0x{1:X4} Length={2}", raw.Length, back.Code, back.Length));
            });

            Case("EndianConverter 大小端", () =>
            {
                byte[] big = EndianConverter.BigEndian.GetBytes(0x01020304);
                int bigValue = EndianConverter.BigEndian.ToInt32(big, 0);
                byte[] little = EndianConverter.LittleEndian.GetBytes((ushort)0x1234);
                double d = EndianConverter.Default.ToDouble(EndianConverter.Default.GetBytes(1.5), 0);

                EndianType original = EndianConverter.DefaultEndianType;
                EndianConverter.DefaultEndianType = EndianType.Big;
                bool switched = ReferenceEquals(EndianConverter.Default, EndianConverter.BigEndian);
                EndianConverter.DefaultEndianType = original;

                return Expect(big.ToHexString(" ") == "01 02 03 04" && bigValue == 0x01020304
                              && d == 1.5 && switched,
                    string.Format("Big={0} 解析={1} Little={2} Double={3} Default切换={4}",
                        big.ToHexString(" "), bigValue, little.ToHexString(" "), d, switched));
            });

            Case("EndianConverter 越界校验", () =>
            {
                var le = EndianConverter.LittleEndian;
                var small = new byte[10];

                // 需要 N 字节但缓冲区只剩不足 N 字节，应抛 ArgumentOutOfRangeException 且带明确说明
                var cases = new Dictionary<string, Action>
                {
                    { "ToUInt16", () => le.ToUInt16(small, 9) },
                    { "ToInt16", () => le.ToInt16(small, 9) },
                    { "ToChar", () => le.ToChar(small, 9) },
                    { "ToInt32", () => le.ToInt32(small, 7) },
                    { "ToUInt32", () => le.ToUInt32(small, 7) },
                    { "ToInt64", () => le.ToInt64(small, 3) },
                    { "ToUInt64", () => le.ToUInt64(small, 3) },
                    { "ToBoolean", () => le.ToBoolean(small, 10) },
                    { "ToSingle", () => le.ToSingle(small, 7) },
                    { "ToDouble", () => le.ToDouble(small, 3) },
                    { "ToDecimal", () => le.ToDecimal(small, 0) },
                    { "ToInt32 负偏移", () => le.ToInt32(small, -1) },
                    { "ToInt32 null", () => le.ToInt32(null, 0) },
                };

                int hit = 0;
                foreach (var kv in cases)
                {
                    try
                    {
                        kv.Value();
                        return Expect(false, kv.Key + " 越界却未抛异常");
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        hit++;
                    }
                    catch (ArgumentNullException)
                    {
                        hit++;
                    }
                }

                // 刚好用完缓冲区的合法读取不应抛异常
                bool tailOk = le.ToUInt16(small, 8) == 0 && le.ToInt32(small, 6) == 0;

                return Expect(hit == cases.Count && tailOk,
                    string.Format("{0} 个越界读取全部抛预期异常，末尾合法读取通过", hit));
            });

            Case("StopwatchHelper 计时", () =>
            {
                long ms = StopwatchHelper.Execute(() => Thread.SpinWait(20000));
                double precise = StopwatchHelper.Measure(() =>
                {
                    int sum = 0;
                    for (int i = 0; i < 10000; i++) sum += i;
                });

                return Expect(ms >= 0 && precise >= 0,
                    string.Format("Execute={0} ms，Measure={1:F4} ms", ms, precise));
            });

            Case("Functions 集合转换", () =>
            {
                int[] source = { 1, 2, 3, 4 };
                ObservableCollection<int> collection = source.ToObservableCollection();
                return Expect(collection.Count == 4 && collection[2] == 3,
                    string.Format("ObservableCollection Count={0} [2]={1}", collection.Count, collection[2]));
            });

            Case("Functions 串口枚举", () =>
            {
                string[] ports = Functions.GetSerialPortNames();
                return string.Format("发现 {0} 个串口：{1}", ports.Length,
                    ports.Length == 0 ? "<无>" : string.Join(", ", ports));
            });

            Case("FileHelper 文本编码往返", () =>
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DemoLogs", "selftest");
                Functions.EnsureDirectory(dir);

                string path = Path.Combine(dir, "probe.txt");
                if (File.Exists(path)) File.Delete(path);

                const string sample = "中文往返测试-ABC";
                FileHelper.WriteFile(path, sample);
                string content = FileHelper.ReadFile(path).Trim();

                FileHelper.FileAdd(path, "|追加");
                bool appended = FileHelper.ReadFile(path).TrimEnd().EndsWith("|追加");

                string legacyPath = Path.Combine(dir, "legacy-gb2312.txt");
                File.WriteAllText(legacyPath, "遗留GB2312文本", Encoding.GetEncoding("gb2312"));
                string legacy = FileHelper.ReadFile(legacyPath).Trim();

                long size = DirectoryHelper.GetFileSize(path);
                string extension = DirectoryHelper.GetExtension(path);
                bool exists = DirectoryHelper.IsExistFile(path);

                return Expect(content == sample && appended && legacy == "遗留GB2312文本"
                              && exists && size > 0 && extension == ".txt",
                    string.Format("UTF-8 往返 \"{0}\"；追加={1}；GB2312 存量文件读回 \"{2}\"；大小 {3} 字节，扩展名 {4}，存在={5}",
                        content, appended, legacy, size, extension, exists));
            });

            Case("INIFile 读写与键枚举", () =>
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DemoLogs", "selftest");
                Functions.EnsureDirectory(dir);

                string path = Path.Combine(dir, "probe.ini");
                if (File.Exists(path)) File.Delete(path);

                var ini = new INIFile(path);
                ini.WriteValue("demo", "mode", "LengthPrefix");
                ini.WriteInt("demo", "port", 9000);
                ini.WriteBool("demo", "echo", true);
                ini.WriteDouble("demo", "gain", 1.25);
                ini.WriteValue("other", "k1", "v1");

                string mode = ini.ReadValue("demo", "mode");
                int port = ini.ReadInt("demo", "port");
                bool echo = ini.ReadBool("demo", "echo");
                double gain = ini.ReadDouble("demo", "gain");
                bool sectionExists = ini.IsSectionExists("demo");
                bool keyExists = ini.IsKeyExists("demo", "port");
                bool keyCaseInsensitive = ini.IsKeyExists("demo", "PORT");
                bool sectionCaseInsensitive = ini.IsSectionExists("DEMO");
                string[] keys = ini.GetKeys("demo");
                string[] sections = ini.GetSectionNames();
                Dictionary<string, string> section = ini.GetSection("demo");

                ini.WriteValue("设备", "名称", "信号源");
                ini.WriteValue("设备", "地址", "GPIB0::12");
                string[] cnKeys = ini.GetKeys("设备");

                bool ok = mode == "LengthPrefix" && port == 9000 && echo && Math.Abs(gain - 1.25) < 1e-9
                          && sectionExists && keyExists && keyCaseInsensitive && sectionCaseInsensitive
                          && keys.Length == 4 && sections.Length == 2 && section.Count == 4
                          && cnKeys.Length == 2;

                return Expect(ok,
                    string.Format("mode={0} port={1} echo={2} gain={3}；键枚举 {4} 项 [{5}]，段枚举 {6} 项，GetSection {7} 项；中文段键 {8} 项 [{9}]",
                        mode, port, echo, gain, keys.Length, string.Join(",", keys), sections.Length,
                        section.Count, cnKeys.Length, string.Join(",", cnKeys)));
            });

            Case("Functions XML 序列化 / XmlHelper", () =>
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DemoLogs", "selftest");
                Functions.EnsureDirectory(dir);

                string path = Path.Combine(dir, "options.xml");
                var options = new DemoOptions { TcpServerPort = 9001, UdpLocalPort = 9002 };
                bool saved = Functions.SerializeToXml(options, path);
                DemoOptions loaded = Functions.DeserializeFromXml<DemoOptions>(path);
                string nodeValue = XmlHelper.GetValue(path, "/DemoOptions/TcpServerPort");

                return Expect(saved && loaded != null && loaded.TcpServerPort == 9001 && nodeValue == "9001",
                    string.Format("保存={0} 回读端口={1} XmlHelper 节点={2}", saved,
                        loaded == null ? -1 : loaded.TcpServerPort, nodeValue));
            });

            Case("EnumExtensions 枚举扩展", () =>
            {
                string description = ProtocolMode.LengthPrefix.GetDescription();
                Dictionary<string, int> map = typeof(ProtocolMode).GetDescriptionAndValue();
                int value = typeof(ProtocolMode).GetValue("Line");
                return Expect(map.Count == 3 && value == (int)ProtocolMode.Line,
                    string.Format("描述={0} 映射数={1} Line={2}", description, map.Count, value));
            });

            Case("CultureInfo / 格式化基线", () =>
            {
                string text = string.Format(CultureInfo.InvariantCulture, "{0:N2}", 1234.5);
                return Expect(text == "1,234.50", "InvariantCulture 数值=" + text);
            });

            _log.Info("自检", string.Format("===== 自检结束：通过 {0} 项，失败 {1} 项 =====", _passed, _failed));
        }

        private void Case(string name, Func<string> body)
        {
            try
            {
                string detail = body();
                _passed++;
                _log.Info("自检", "[OK] " + name + " → " + detail);
            }
            catch (Exception ex)
            {
                _failed++;
                _log.Error("自检", "[FAIL] " + name + " → " + ex.Message);
            }
        }

        private static string Expect(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("断言失败：" + detail);
            return detail;
        }
    }
}
