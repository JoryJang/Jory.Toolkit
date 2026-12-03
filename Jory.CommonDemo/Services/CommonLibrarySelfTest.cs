using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Jory.Common;
using Jory.CommonDemo.Models;

namespace Jory.CommonDemo.Services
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
                bool ip = Functions.IsValidIPAddress("192.168.1.10");
                bool mac = Functions.IsValidMacAddress("00-11-22-33-44-55");
                bool hex = Functions.IsHexString("DEADBEEF");
                bool digit = Functions.IsDigit("12345");
                bool letter = Functions.IsLetter("abc");
                bool mix = Functions.IsNumericOrLetter("a1b2");
                return Expect(ip && mac && hex && digit && letter && mix,
                    string.Format("IP={0} MAC={1} HEX={2} 数字={3} 字母={4} 混合={5}", ip, mac, hex, digit, letter, mix));
            });

            Case("Functions 字符串处理", () =>
            {
                string reversed = Functions.ReverseString("ABC");
                string trimmed = " a b\tc ".RemoveWhiteSpace();
                string ch = Functions.CharToString('Z');
                return Expect(reversed == "CBA" && trimmed == "abc" && ch == "Z",
                    string.Format("Reverse={0} 去空白={1} CharToString={2}", reversed, trimmed, ch));
            });

            Case("Functions Hex 转换", () =>
            {
                byte[] bytes = Functions.HexToByteArray("0x0A-FF 10");
                string hex = bytes.ToHexStr(" ");
                string ascii = Functions.HexToASCII("414243");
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
                byte[] i16 = Functions.Int16ToBytes(0x1234);
                byte[] i32 = Functions.Int32ToBytes(0x01020304);
                int roundTrip = i32.ToBigEndianInt32();
                short roundTrip16 = i16.ToBigEndianInt16();
                byte[] slice = i32.GetRange(1, 2);
                byte[] swapped = Functions.SwapEndian32((byte[])i32.Clone());

                return Expect(roundTrip == 0x01020304 && roundTrip16 == 0x1234
                              && slice.ToHexStr(" ") == "02 03" && swapped.ToHexStr(" ") == "04 03 02 01",
                    string.Format("I16={0} I32={1} 解析={2}/{3} 切片={4} 交换={5}",
                        i16.ToHexStr(" "), i32.ToHexStr(" "), roundTrip, roundTrip16,
                        slice.ToHexStr(" "), swapped.ToHexStr(" ")));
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
                byte[] packedDecimal = DecimalConverter.ToBytes(123.456m);
                decimal unpacked = DecimalConverter.FromBytes(packedDecimal);

                EndianType original = EndianConverter.DefaultEndianType;
                EndianConverter.DefaultEndianType = EndianType.Big;
                bool switched = ReferenceEquals(EndianConverter.Default, EndianConverter.BigEndian);
                EndianConverter.DefaultEndianType = original;

                return Expect(big.ToHexStr(" ") == "01 02 03 04" && bigValue == 0x01020304
                              && d == 1.5 && unpacked == 123.456m && switched,
                    string.Format("Big={0} 解析={1} Little={2} Double={3} Decimal={4} Default切换={5}",
                        big.ToHexStr(" "), bigValue, little.ToHexStr(" "), d, unpacked, switched));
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
                Functions.CreateDir(dir);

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
                Functions.CreateDir(dir);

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
                Functions.CreateDir(dir);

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
