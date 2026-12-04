using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jory.Communication;
using Jory.Communication.Buffers;
using Jory.Communication.Sockets;

namespace Jory.Communication.Tests
{
    /// <summary>
    /// 通信库自检：覆盖分包器、Sockets 内核层与 Comm 门面层。
    /// 门面层按重构后的契约分组——生命周期（IComm）、流式双工（IStreamConnection）、
    /// 监听器（IListener）、数据报（IDatagramChannel）、请求响应（IRequestResponseClient）与重连策略（ReconnectManager）。
    /// </summary>
    internal static class Program
    {
        private static int _failures;

        private static int Main()
        {
            // ---------- 基础设施 ----------
            Run("SegmentBufferPool 租赁/归还/容量上限", TestSegmentBufferPool);
            Run("ByteArrayPool 分桶复用与超限忽略", TestByteArrayPool);

            // ---------- 分包器 ----------
            Run("DelimiterPacketReader 粘包与拆包", TestDelimiterPacketReader);
            Run("DelimiterPacketReader 多字节分隔符", TestMultiByteDelimiter);
            Run("LengthPrefixPacketReader 半包与连续帧", TestLengthPrefixReader);
            Run("LengthPrefixPacketReader 长度含前缀与大端", TestLengthPrefixIncludesHeader);
            Run("LengthPrefixPacketReader 非法长度拒绝", TestLengthPrefixInvalid);
            Run("FixedLengthPacketReader 定长切帧", TestFixedLengthReader);

            // ---------- Sockets 内核层 ----------
            Run("大包收发完整性（部分发送）", TestLargePayload);
            Run("分包事件端到端", TestPacketFraming);
            Run("内核层断线只上报不重连", TestClientReportsClosedOnly);
            Run("Stop/Start 复用同一客户端", TestRestartClient);
            Run("会话关闭事件只触发一次", TestCloseOnce);
            Run("服务端反复启停", TestServerStartStopLoop);
            Run("多会话并发", TestManySessions);
            Run("UDP 数据报收发与空数据报", TestUdpDatagram);
            Run("UDP 超长数据报截断检测", TestUdpTruncation);
            Run("UDP 连接模式过滤非对端来源", TestUdpConnectFilter);
            Run("UDP 多线程并发发送", TestUdpConcurrentSend);
            Run("UDP 关闭幂等与重新打开", TestUdpLifecycle);
            Run("UDP 组播双监听", TestUdpMulticast);

            // ---------- Comm 门面层 ----------
            Run("TcpServerComm/TcpClientComm 回显与广播", TestTcpCommEcho);
            Run("TcpClientComm 分包器与服务端对称", TestTcpCommFraming);
            Run("ConnectionBase 状态机与错误契约", TestCommStateMachine);
            Run("会话视图随连接建立与移除", TestSessionViewLifecycle);
            Run("UdpComm 数据报收发与应答", TestUdpComm);
            Run("UdpComm 固定远端", TestUdpCommFixedRemote);
            Run("UdpComm 关闭后同端口重建", TestUdpCommReopen);
            Run("HttpComm GET/POST/自定义方法", TestHttpComm);
            Run("ReconnectManager 断线重连", TestReconnectManager);
            Run("ReconnectManager 重试耗尽", TestReconnectManagerGivesUp);

            Console.WriteLine();
            Console.WriteLine(_failures == 0 ? "全部通过" : "失败 " + _failures + " 项");
            return _failures == 0 ? 0 : 1;
        }

        // ====================================================================
        // 基础设施
        // ====================================================================

        private static void TestSegmentBufferPool()
        {
            using (var pool = new SegmentBufferPool(1024, 4, 2))
            {
                Assert(pool.CapacityBlocks == 4, "初始段容量错误");

                var rented = new List<KeyValuePair<byte[], int>>();

                for (int i = 0; i < 8; i++)
                {
                    byte[] buffer;
                    int offset;
                    Assert(pool.TryRent(out buffer, out offset), "第 " + (i + 1) + " 块租赁失败");
                    rented.Add(new KeyValuePair<byte[], int>(buffer, offset));
                }

                Assert(pool.CapacityBlocks == 8, "扩容后容量错误");

                for (int i = 0; i < rented.Count; i++)
                {
                    for (int j = i + 1; j < rented.Count; j++)
                    {
                        bool same = ReferenceEquals(rented[i].Key, rented[j].Key) && rented[i].Value == rented[j].Value;
                        Assert(!same, "存在重复出租的块");
                    }
                }

                byte[] extra;
                int extraOffset;
                Assert(!pool.TryRent(out extra, out extraOffset), "达到段上限后仍返回了块");

                foreach (KeyValuePair<byte[], int> item in rented)
                {
                    Assert(pool.Return(item.Key, item.Value), "归还未成功");
                }

                Assert(pool.RentedBlockCount == 0, "归还后占用计数不为 0");
                Assert(!pool.Return(rented[0].Key, rented[0].Value), "重复归还未被拒绝");

                for (int i = 0; i < 8; i++)
                {
                    byte[] buffer;
                    int offset;
                    Assert(pool.TryRent(out buffer, out offset), "归还后重新租赁失败");
                }
            }
        }

        private static void TestByteArrayPool()
        {
            var pool = new ByteArrayPool(1024, 2);

            Assert(pool.MaxArrayLength == 1024, "最大可回收长度错误");

            byte[] first = pool.Rent(100);
            Assert(first.Length == 128, "租赁长度未向上取到桶尺寸：" + first.Length);

            pool.Return(first);
            byte[] second = pool.Rent(100);
            Assert(ReferenceEquals(first, second), "归还后的数组未被复用");

            pool.Return(second, true);
            byte[] third = pool.Rent(100);
            Assert(third[0] == 0, "clearArray 未清零");

            byte[] oversized = pool.Rent(2000);
            Assert(oversized.Length == 2000, "超出池范围的租赁长度错误：" + oversized.Length);
            pool.Return(oversized);

            Assert(pool.Rent(0).Length >= 1, "零长度租赁返回了空数组");
        }

        // ====================================================================
        // 分包器
        // ====================================================================

        private static void TestDelimiterPacketReader()
        {
            using (var reader = new DelimiterPacketReader((byte)'\n'))
            {
                byte[] first = Encoding.ASCII.GetBytes("AB\nCD");
                IList<byte[]> packets = reader.TryReadPackets(first, 0, first.Length);

                Assert(packets != null && packets.Count == 1, "粘包解析数量错误");
                Assert(Encoding.ASCII.GetString(packets[0]) == "AB", "第一帧内容错误");
                Assert(reader.PendingBytes == 2, "半包缓存长度错误");

                byte[] second = Encoding.ASCII.GetBytes("\nEF\n");
                packets = reader.TryReadPackets(second, 0, second.Length);

                Assert(packets != null && packets.Count == 2, "拆包后解析数量错误");
                Assert(Encoding.ASCII.GetString(packets[0]) == "CD", "第二帧内容错误");
                Assert(Encoding.ASCII.GetString(packets[1]) == "EF", "第三帧内容错误");
                Assert(reader.PendingBytes == 0, "解析完成后缓存未清空");

                packets = reader.TryReadPackets(new byte[] { 1, 2, 3 }, 0, 3);
                Assert(packets == null, "无分隔符时应返回 null");
                Assert(reader.PendingBytes == 3, "无分隔符时应缓存数据");

                reader.Reset();
                Assert(reader.PendingBytes == 0, "Reset 未清空缓存");
            }
        }

        private static void TestMultiByteDelimiter()
        {
            // 多字节分隔符 "\r\n"：跨包到达时不能漏匹配
            using (var reader = new DelimiterPacketReader(new byte[] { (byte)'\r', (byte)'\n' }, false, 1024))
            {
                byte[] first = Encoding.ASCII.GetBytes("A\r\nB\r");
                IList<byte[]> packets = reader.TryReadPackets(first, 0, first.Length);

                Assert(packets != null && packets.Count == 1, "首个完整帧数量错误");
                Assert(Encoding.ASCII.GetString(packets[0]) == "A", "首个完整帧内容错误");
                Assert(reader.PendingBytes == 2, "分隔符被拆开时半包长度错误：" + reader.PendingBytes);

                byte[] second = Encoding.ASCII.GetBytes("\n");
                packets = reader.TryReadPackets(second, 0, second.Length);

                Assert(packets != null && packets.Count == 1, "跨包分隔符未拼出完整帧");
                Assert(Encoding.ASCII.GetString(packets[0]) == "B", "第二帧内容错误");
                Assert(reader.PendingBytes == 0, "解析完成后缓存未清空");
            }

            // 超过单帧上限时丢弃缓存，避免异常对端把内存拖爆
            using (var reader = new DelimiterPacketReader((byte)'\n', false, 16))
            {
                IList<byte[]> packets = reader.TryReadPackets(new byte[64], 0, 64);
                Assert(packets == null, "超限数据不应产出帧");
                Assert(reader.PendingBytes == 0, "超限后缓存未丢弃：" + reader.PendingBytes);
            }
        }

        private static void TestLengthPrefixReader()
        {
            // 4 字节小端长度头（只表示负载长度）
            using (var reader = new LengthPrefixPacketReader(4, true, false, 1024))
            {
                byte[] stream = new byte[13];
                stream[0] = 3; // 小端 3
                stream[4] = (byte)'A';
                stream[5] = (byte)'B';
                stream[6] = (byte)'C';
                stream[7] = 2;
                stream[11] = (byte)'D';
                stream[12] = (byte)'E';

                IList<byte[]> packets = reader.TryReadPackets(stream, 0, 5);
                Assert(packets == null, "长度头未收全时不应产出帧");
                Assert(reader.PendingBytes == 5, "半包缓存长度错误：" + reader.PendingBytes);

                packets = reader.TryReadPackets(stream, 5, stream.Length - 5);
                Assert(packets != null && packets.Count == 2, "连续帧解析数量错误");
                Assert(Encoding.ASCII.GetString(packets[0]) == "ABC", "第一帧内容错误");
                Assert(Encoding.ASCII.GetString(packets[1]) == "DE", "第二帧内容错误");
                Assert(reader.PendingBytes == 0, "解析完成后缓存未清空");
            }
        }

        private static void TestLengthPrefixIncludesHeader()
        {
            // 2 字节大端长度头，长度值包含前缀自身
            using (var reader = new LengthPrefixPacketReader(2, false, true, 1024))
            {
                byte[] frame = { 0, 5, (byte)'X', (byte)'Y', (byte)'Z' };
                IList<byte[]> packets = reader.TryReadPackets(frame, 0, frame.Length);

                Assert(packets != null && packets.Count == 1, "含前缀长度解析数量错误");
                Assert(Encoding.ASCII.GetString(packets[0]) == "XYZ", "含前缀长度解析内容错误");
                Assert(reader.PendingBytes == 0, "解析完成后缓存未清空");
            }
        }

        private static void TestLengthPrefixInvalid()
        {
            using (var reader = new LengthPrefixPacketReader(4, true, false, 64))
            {
                bool thrown = false;
                try
                {
                    reader.TryReadPackets(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, 0, 4);
                }
                catch (InvalidDataException)
                {
                    thrown = true;
                }

                Assert(thrown, "负长度前缀未抛出 InvalidDataException");
                Assert(reader.PendingBytes == 0, "非法长度前缀后缓存未清空");
            }

            using (var reader = new LengthPrefixPacketReader(4, true, false, 64))
            {
                bool thrown = false;
                try
                {
                    // 声明 100 字节负载，超过 64 字节上限
                    reader.TryReadPackets(new byte[] { 100, 0, 0, 0 }, 0, 4);
                }
                catch (InvalidDataException)
                {
                    thrown = true;
                }

                Assert(thrown, "超上限长度前缀未抛出 InvalidDataException");
            }
        }

        private static void TestFixedLengthReader()
        {
            using (var reader = new FixedLengthPacketReader(4))
            {
                byte[] data = { 1, 2, 3, 4, 5, 6, 7, 8, 9 };
                IList<byte[]> packets = reader.TryReadPackets(data, 0, data.Length);

                Assert(packets != null && packets.Count == 2, "定长切帧数量错误");
                Assert(packets[0].Length == 4 && packets[0][0] == 1 && packets[0][3] == 4, "第一帧内容错误");
                Assert(packets[1][0] == 5 && packets[1][3] == 8, "第二帧内容错误");
                Assert(reader.PendingBytes == 1, "剩余半包长度错误：" + reader.PendingBytes);

                packets = reader.TryReadPackets(new byte[] { 10, 11, 12 }, 0, 3);
                Assert(packets != null && packets.Count == 1, "补齐后未切出完整帧");
                Assert(packets[0][0] == 9 && packets[0][3] == 12, "补齐帧内容错误");
                Assert(reader.PendingBytes == 0, "解析完成后缓存未清空");
            }
        }

        // ====================================================================
        // Sockets 内核层
        // ====================================================================

        private static void TestLargePayload()
        {
            const int payloadSize = 512 * 1024;

            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, data) => src.Send(data);
                server.Start();

                using (var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port))
                {
                    var connected = new ManualResetEventSlim(false);
                    var completed = new ManualResetEventSlim(false);
                    var received = new MemoryStream(payloadSize);
                    var gate = new object();

                    client.Closed += (c, ex) => Debug.WriteLine("客户端关闭：" + ex);
                    client.Error += (c, ex) => Debug.WriteLine("客户端异常：" + ex);
                    client.Connected += c => connected.Set();
                    client.DataReceived += (c, data) =>
                    {
                        lock (gate)
                        {
                            received.Write(data, 0, data.Length);
                            if (received.Length >= payloadSize) completed.Set();
                        }
                    };

                    client.Start();
                    Assert(connected.Wait(5000), "客户端 5s 内未连接");

                    byte[] payload = CreatePayload(payloadSize, 1);
                    const int chunkSize = 32 * 1024;
                    for (int offset = 0; offset < payloadSize; offset += chunkSize)
                    {
                        int count = Math.Min(chunkSize, payloadSize - offset);
                        Assert(client.Send(payload, offset, count), "发送失败");
                    }

                    Assert(completed.Wait(15000), "15s 内未收齐回显数据");

                    byte[] actual;
                    lock (gate)
                    {
                        actual = received.ToArray();
                    }

                    Assert(actual.Length == payloadSize, "回显长度错误：" + actual.Length);
                    Assert(Hash(actual) == Hash(payload), "回显内容不一致");
                }
            }
        }

        private static void TestPacketFraming()
        {
            var packets = new List<string>();
            var gate = new object();
            var completed = new ManualResetEventSlim(false);

            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');
                server.SessionAccepted += (srv, session) =>
                    session.PacketsReceived += (src, list) =>
                    {
                        foreach (byte[] packet in list)
                        {
                            src.Send(packet);
                            src.Send(new byte[] { (byte)'\n' });
                        }
                    };
                server.Start();

                using (var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port))
                {
                    client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');

                    var connected = new ManualResetEventSlim(false);
                    client.Connected += c => connected.Set();
                    client.PacketsReceived += (c, list) =>
                    {
                        lock (gate)
                        {
                            foreach (byte[] packet in list) packets.Add(Encoding.ASCII.GetString(packet));
                            if (packets.Count >= 3) completed.Set();
                        }
                    };

                    client.Start();
                    Assert(connected.Wait(5000), "客户端 5s 内未连接");

                    client.Send(Encoding.ASCII.GetBytes("AAA\nBBB\n"));
                    Thread.Sleep(50);
                    client.Send(Encoding.ASCII.GetBytes("CCC\n"));

                    Assert(completed.Wait(5000), "5s 内未收到 3 个完整包，实际 " + packets.Count);

                    lock (gate)
                    {
                        Assert(packets.Count == 3, "包数量错误：" + packets.Count);
                        Assert(packets[0] == "AAA", "第 1 包内容错误：" + packets[0]);
                        Assert(packets[1] == "BBB", "第 2 包内容错误：" + packets[1]);
                        Assert(packets[2] == "CCC", "第 3 包内容错误：" + packets[2]);
                    }
                }
            }
        }

        /// <summary>
        /// 重构后内核层只做"单次连接 + 断线通知"，不再自带重连；
        /// 自动重连统一由 ReconnectManager 承担（见后续门面层用例）。
        /// </summary>
        private static void TestClientReportsClosedOnly()
        {
            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, data) => src.Send(data);
                server.Start();

                using (var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port))
                {
                    var connected = new ManualResetEventSlim(false);
                    var closed = new ManualResetEventSlim(false);
                    client.Connected += c => connected.Set();
                    client.Closed += (c, ex) => closed.Set();

                    client.Start();
                    Assert(connected.Wait(5000), "首次连接失败");

                    server.Stop();
                    Assert(closed.Wait(5000), "服务端停止后客户端未收到关闭通知");

                    connected.Reset();
                    server.Start();
                    Thread.Sleep(1500);

                    Assert(!client.IsConnected, "内核层在重构后不应再自动重连");
                    Assert(!connected.IsSet, "内核层不应在断线后自行重建连接");
                }
            }
        }

        private static void TestRestartClient()
        {
            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, data) => src.Send(data);
                server.Start();

                using (var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port))
                {
                    var connected = new ManualResetEventSlim(false);
                    client.Connected += c => connected.Set();

                    client.Start();
                    Assert(connected.Wait(5000), "首次连接失败");

                    client.Stop();
                    Assert(!client.IsConnected, "Stop 后仍报告已连接");

                    connected.Reset();
                    client.Start();
                    Assert(connected.Wait(5000), "Stop 后重新 Start 未能连接");

                    var echo = new ManualResetEventSlim(false);
                    var received = new MemoryStream();
                    var gate = new object();
                    client.DataReceived += (c, data) =>
                    {
                        lock (gate)
                        {
                            received.Write(data, 0, data.Length);
                            echo.Set();
                        }
                    };

                    Assert(client.Send(new byte[] { 0x31, 0x32 }), "复用后发送失败");
                    Assert(echo.Wait(5000), "复用后未收到回显");

                    lock (gate)
                    {
                        Assert(received.Length == 2, "复用后回显长度错误");
                    }
                }
            }
        }

        private static void TestCloseOnce()
        {
            int closedCount = 0;
            var closed = new ManualResetEventSlim(false);

            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) =>
                {
                    session.Closed += (s, ex) =>
                    {
                        Interlocked.Increment(ref closedCount);
                        closed.Set();
                    };
                    session.Close();
                    session.Close();
                    session.Dispose();
                };
                server.Start();

                using (var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port))
                {
                    client.Start();
                    Assert(closed.Wait(5000), "会话未关闭");
                    Thread.Sleep(200);
                    Assert(closedCount == 1, "关闭事件触发次数错误：" + closedCount);
                }
            }
        }

        private static void TestServerStartStopLoop()
        {
            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, data) => src.Send(data);

                for (int i = 0; i < 20; i++)
                {
                    server.Start();
                    Assert(server.IsActive, "第 " + i + " 轮未进入监听状态");

                    using (var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port))
                    {
                        var connected = new ManualResetEventSlim(false);
                        client.Connected += c => connected.Set();
                        client.Start();
                        Assert(connected.Wait(3000), "第 " + i + " 轮连接失败");
                    }

                    server.Stop();
                    Assert(!server.IsActive, "第 " + i + " 轮停止后仍为活动状态");
                }

                Assert(server.SessionCount == 0, "停止后残留会话：" + server.SessionCount);
            }
        }

        private static void TestManySessions()
        {
            const int sessionCount = 20;
            const int payloadSize = 4096;

            using (var server = new TcpServer(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, data) => src.Send(data);
                server.Start();

                var clients = new List<TcpClientConnection>();
                var connectedFlags = new List<ManualResetEventSlim>();
                var completedFlags = new List<ManualResetEventSlim>();
                var streams = new List<MemoryStream>();
                var payloads = new List<byte[]>();
                object gate = new object();

                try
                {
                    for (int i = 0; i < sessionCount; i++)
                    {
                        var client = new TcpClientConnection("127.0.0.1", server.LocalEndPoint.Port);
                        var connectedFlag = new ManualResetEventSlim(false);
                        var completedFlag = new ManualResetEventSlim(false);
                        var stream = new MemoryStream(payloadSize);
                        byte[] payload = CreatePayload(payloadSize, 100 + i);

                        client.Connected += c => connectedFlag.Set();
                        client.DataReceived += (c, data) =>
                        {
                            lock (gate)
                            {
                                stream.Write(data, 0, data.Length);
                                if (stream.Length >= payloadSize) completedFlag.Set();
                            }
                        };

                        clients.Add(client);
                        connectedFlags.Add(connectedFlag);
                        completedFlags.Add(completedFlag);
                        streams.Add(stream);
                        payloads.Add(payload);

                        client.Start();
                    }

                    for (int i = 0; i < sessionCount; i++)
                    {
                        Assert(connectedFlags[i].Wait(8000), "会话 " + i + " 连接超时");
                    }

                    for (int i = 0; i < sessionCount; i++)
                    {
                        Assert(clients[i].Send(payloads[i]), "会话 " + i + " 发送失败");
                    }

                    for (int i = 0; i < sessionCount; i++)
                    {
                        Assert(completedFlags[i].Wait(15000), "会话 " + i + " 未收齐回显");
                    }

                    for (int i = 0; i < sessionCount; i++)
                    {
                        byte[] actual;
                        lock (gate)
                        {
                            actual = streams[i].ToArray();
                        }

                        Assert(Hash(actual) == Hash(payloads[i]), "会话 " + i + " 回显内容不一致");
                    }

                    Assert(server.SessionCount >= sessionCount, "服务端会话数不足：" + server.SessionCount);
                }
                finally
                {
                    foreach (TcpClientConnection client in clients) client.Dispose();
                }
            }
        }

        private static void TestUdpDatagram()
        {
            using (var receiver = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var sender = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var packets = new List<UdpPacket>();
                var gate = new object();
                var completed = new ManualResetEventSlim(false);

                receiver.DatagramReceived += (endpoint, packet) =>
                {
                    lock (gate)
                    {
                        packets.Add(packet);
                        if (packets.Count >= 2) completed.Set();
                    }
                };

                receiver.Open();
                sender.Open();

                Assert(receiver.LocalEndPoint.Port != 0, "端口 0 未回填为系统分配端口");

                Assert(sender.Send(Encoding.ASCII.GetBytes("hello"), receiver.LocalEndPoint), "文本数据报发送失败");
                Assert(sender.Send(new byte[0], receiver.LocalEndPoint), "空数据报发送失败");

                Assert(completed.Wait(5000), "5s 内未收到 2 个数据报");

                lock (gate)
                {
                    Assert(packets.Count == 2, "数据报数量错误：" + packets.Count);
                    Assert(packets[0].Length == 5, "负载长度错误：" + packets[0].Length);
                    Assert(Encoding.ASCII.GetString(packets[0].Payload) == "hello", "负载内容错误");
                    Assert(!packets[0].Truncated, "完整数据报被标记截断");

                    var remote = packets[0].RemoteEndPoint as IPEndPoint;
                    Assert(remote != null, "来源端点类型错误");
                    Assert(remote.Port == sender.LocalEndPoint.Port, "来源端口错误：" + remote.Port);

                    Assert(packets[1].Length == 0, "空数据报长度错误：" + packets[1].Length);
                }

                Assert(sender.LastActiveTime != default(DateTime), "发送成功后未更新时间戳");
            }
        }

        private static void TestUdpTruncation()
        {
            using (var receiver = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var sender = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                receiver.ReceiveBufferSize = 512;

                UdpPacket received = null;
                var gotPacket = new ManualResetEventSlim(false);
                var gotFailure = new ManualResetEventSlim(false);
                SocketError failureCode = SocketError.Success;

                receiver.ReceiveFailed += (endpoint, remote, error) =>
                {
                    failureCode = error;
                    gotFailure.Set();
                };
                receiver.DatagramReceived += (endpoint, packet) =>
                {
                    received = packet;
                    gotPacket.Set();
                };

                receiver.Open();
                sender.Open();

                Assert(sender.Send(new byte[2000], receiver.LocalEndPoint), "超长数据报发送失败");
                Assert(gotPacket.Wait(5000), "5s 内未收到数据报");
                Assert(gotFailure.Wait(2000), "未触发 ReceiveFailed");

                Assert(received.Truncated, "超长数据报未标记截断");
                Assert(received.Length <= 512, "截断后长度超过接收缓冲区：" + received.Length);
                Assert(failureCode == SocketError.MessageSize, "截断错误码错误：" + failureCode);
            }
        }

        private static void TestUdpConnectFilter()
        {
            using (var local = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var peer = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var intruder = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var received = new List<string>();
                var gate = new object();
                var gotPacket = new ManualResetEventSlim(false);

                local.DatagramReceived += (endpoint, packet) =>
                {
                    lock (gate)
                    {
                        received.Add(Encoding.ASCII.GetString(packet.Payload));
                        gotPacket.Set();
                    }
                };

                local.Open();
                peer.Open();
                intruder.Open();

                local.Connect(peer.LocalEndPoint);
                Assert(local.IsConnected, "Connect 后未标记已连接");

                Assert(intruder.Send(Encoding.ASCII.GetBytes("spoof"), local.LocalEndPoint), "伪造数据报发送失败");
                Thread.Sleep(300);

                Assert(peer.Send(Encoding.ASCII.GetBytes("real"), local.LocalEndPoint), "对端数据报发送失败");
                Assert(gotPacket.Wait(5000), "5s 内未收到对端数据报");

                Thread.Sleep(200);
                lock (gate)
                {
                    Assert(received.Count == 1, "已连接端点收到了非对端来源的数据报：" + string.Join(",", received));
                    Assert(received[0] == "real", "负载内容错误：" + received[0]);
                }

                var peerGot = new ManualResetEventSlim(false);
                string peerText = null;
                peer.DatagramReceived += (endpoint, packet) =>
                {
                    peerText = Encoding.ASCII.GetString(packet.Payload);
                    peerGot.Set();
                };

                Assert(local.Send(Encoding.ASCII.GetBytes("back")), "已连接端点无参发送失败");
                Assert(peerGot.Wait(5000), "对端 5s 内未收到已连接端点的数据报");
                Assert(peerText == "back", "对端收到内容错误：" + peerText);

                bool rejected = false;
                try
                {
                    intruder.Send(Encoding.ASCII.GetBytes("x"));
                }
                catch (InvalidOperationException)
                {
                    rejected = true;
                }

                Assert(rejected, "未连接端点无参发送未抛出 InvalidOperationException");
            }
        }

        private static void TestUdpConcurrentSend()
        {
            const int senderCount = 4;
            const int perSender = 25;
            const int payloadSize = 64;
            int expected = senderCount * perSender;

            using (var receiver = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var sender = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var ids = new HashSet<int>();
                var gate = new object();
                var completed = new ManualResetEventSlim(false);

                receiver.ReceiveBufferSize = 64 * 1024;
                receiver.DatagramReceived += (endpoint, packet) =>
                {
                    if (packet.Length != payloadSize) return;

                    int id = BitConverter.ToInt32(packet.Payload, 0);
                    lock (gate)
                    {
                        ids.Add(id);
                        if (ids.Count >= expected) completed.Set();
                    }
                };

                receiver.Open();
                sender.Open();

                var threads = new List<Thread>();
                for (int t = 0; t < senderCount; t++)
                {
                    int baseId = t * perSender;
                    var thread = new Thread(() =>
                    {
                        for (int i = 0; i < perSender; i++)
                        {
                            int id = baseId + i;
                            byte[] payload = new byte[payloadSize];
                            Buffer.BlockCopy(BitConverter.GetBytes(id), 0, payload, 0, 4);
                            sender.Send(payload, receiver.LocalEndPoint);
                        }
                    });
                    threads.Add(thread);
                    thread.Start();
                }

                foreach (Thread thread in threads) thread.Join();
                Assert(completed.Wait(10000), "10s 内未收齐数据报，实际 " + ids.Count + "/" + expected);

                lock (gate)
                {
                    Assert(ids.Count == expected, "数据报数量错误：" + ids.Count);
                }
            }
        }

        private static void TestUdpLifecycle()
        {
            var endpoint = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0));
            int closedCount = 0;
            endpoint.Closed += (ep, reason) => Interlocked.Increment(ref closedCount);

            endpoint.Open();
            Assert(endpoint.IsOpen, "Open 后状态错误");

            int port = endpoint.LocalEndPoint.Port;
            Assert(port != 0, "端口未回填");

            endpoint.Close();
            endpoint.Close();

            Assert(!endpoint.IsOpen, "Close 后仍为打开状态");
            Assert(closedCount == 1, "关闭事件触发次数错误：" + closedCount);
            Assert(!endpoint.Send(new byte[] { 0x01 }, new IPEndPoint(IPAddress.Loopback, port)), "关闭后发送未返回 false");

            endpoint.Open();
            Assert(endpoint.IsOpen, "重新打开失败");

            using (var sender = new UdpEndpoint(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var gotPacket = new ManualResetEventSlim(false);
                endpoint.DatagramReceived += (ep, packet) => gotPacket.Set();

                sender.Open();
                Assert(sender.Send(Encoding.ASCII.GetBytes("again"), endpoint.LocalEndPoint), "重新打开后发送失败");
                Assert(gotPacket.Wait(5000), "重新打开后 5s 内未收到数据报");
            }

            endpoint.Dispose();
        }

        private static void TestUdpMulticast()
        {
            IPAddress group = IPAddress.Parse("239.255.42.99");
            int port = GetFreeUdpPort();

            using (var first = new UdpEndpoint(new IPEndPoint(IPAddress.Any, port)))
            using (var second = new UdpEndpoint(new IPEndPoint(IPAddress.Any, port)))
            using (var sender = new UdpEndpoint(new IPEndPoint(IPAddress.Any, 0)))
            {
                first.ReuseAddress = true;
                second.ReuseAddress = true;

                int firstCount = 0;
                int secondCount = 0;
                var allReceived = new ManualResetEventSlim(false);
                object gate = new object();

                first.DatagramReceived += (ep, packet) =>
                {
                    lock (gate)
                    {
                        firstCount++;
                        if (firstCount > 0 && secondCount > 0) allReceived.Set();
                    }
                };
                second.DatagramReceived += (ep, packet) =>
                {
                    lock (gate)
                    {
                        secondCount++;
                        if (firstCount > 0 && secondCount > 0) allReceived.Set();
                    }
                };

                first.Open();
                first.JoinMulticastGroup(group);

                second.Open();
                second.JoinMulticastGroup(group);

                sender.Open();

                Assert(sender.Send(Encoding.ASCII.GetBytes("multicast"), new IPEndPoint(group, port)), "组播发送失败");
                Assert(allReceived.Wait(5000), "5s 内两个监听者未都收到组播，实际 " + firstCount + "/" + secondCount);

                first.LeaveMulticastGroup(group);
                second.LeaveMulticastGroup(group);
            }
        }

        // ====================================================================
        // Comm 门面层：流式双工 + 监听器
        // ====================================================================

        private static void TestTcpCommEcho()
        {
            using (var server = new TcpServerComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, e) => SendQuietly(session, e.Data);

                server.OpenAsync().GetAwaiter().GetResult();
                Assert(server.IsOpen, "服务端未进入 Open 状态");
                Assert(server.LocalEndPoint.Port != 0, "服务端端口未回填");

                using (var client = new TcpClientComm("127.0.0.1", server.LocalEndPoint.Port))
                {
                    var echo = new ManualResetEventSlim(false);
                    var broadcast = new ManualResetEventSlim(false);
                    var stream = new MemoryStream();
                    var gate = new object();
                    string remote = null;

                    client.DataReceived += (src, e) =>
                    {
                        lock (gate)
                        {
                            stream.Write(e.Data, 0, e.Data.Length);
                            remote = e.Remote;
                            if (stream.Length >= 4) echo.Set();
                            if (stream.Length >= 6) broadcast.Set();
                        }
                    };

                    client.OpenAsync().GetAwaiter().GetResult();
                    Assert(client.IsOpen, "客户端未进入 Open 状态");
                    Assert(client.IsConnected, "客户端未报告已连接");

                    client.SendAsync(Encoding.ASCII.GetBytes("comm")).GetAwaiter().GetResult();
                    Assert(echo.Wait(5000), "5s 内未收到回显");
                    Assert(!string.IsNullOrEmpty(remote), "DataReceived 的 Remote 为空");

                    Assert(WaitUntil(() => server.SessionCount == 1, 5000), "服务端会话数未变为 1：" + server.SessionCount);
                    Assert(server.Broadcast(new byte[] { 0x01, 0x02 }) == 1, "广播入队的会话数错误");
                    Assert(broadcast.Wait(5000), "5s 内未收到广播数据");

                    byte[] actual;
                    lock (gate)
                    {
                        actual = stream.ToArray();
                    }

                    Assert(actual.Length == 6, "接收字节数错误：" + actual.Length);
                    Assert(Encoding.ASCII.GetString(actual, 0, 4) == "comm", "回显内容错误");
                    Assert(actual[4] == 0x01 && actual[5] == 0x02, "广播内容错误");

                    client.CloseAsync().GetAwaiter().GetResult();
                    Assert(!client.IsOpen, "关闭后仍报告已打开");
                    Assert(WaitUntil(() => server.SessionCount == 0, 5000), "会话视图未被移除：" + server.SessionCount);
                }
            }
        }

        private static void TestTcpCommFraming()
        {
            var packets = new List<string>();
            var gate = new object();
            var completed = new ManualResetEventSlim(false);

            using (var server = new TcpServerComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');
                server.SessionAccepted += (srv, session) =>
                    session.PacketsReceived += (src, e) =>
                    {
                        foreach (byte[] packet in e.Packets)
                        {
                            SendQuietly(session, Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(packet) + "\n"));
                        }
                    };

                server.OpenAsync().GetAwaiter().GetResult();

                using (var client = new TcpClientComm("127.0.0.1", server.LocalEndPoint.Port))
                {
                    client.PacketReaderFactory = () => new DelimiterPacketReader((byte)'\n');
                    client.PacketsReceived += (src, e) =>
                    {
                        lock (gate)
                        {
                            foreach (byte[] packet in e.Packets) packets.Add(Encoding.ASCII.GetString(packet));
                            if (packets.Count >= 3) completed.Set();
                        }
                    };

                    client.OpenAsync().GetAwaiter().GetResult();

                    client.SendAsync(Encoding.ASCII.GetBytes("AAA\nBBB\n")).GetAwaiter().GetResult();
                    Thread.Sleep(50);
                    client.SendAsync(Encoding.ASCII.GetBytes("CCC\n")).GetAwaiter().GetResult();

                    Assert(completed.Wait(5000), "5s 内未收到 3 个完整包，实际 " + packets.Count);

                    lock (gate)
                    {
                        Assert(packets.Count == 3, "包数量错误：" + packets.Count);
                        Assert(packets[0] == "AAA" && packets[1] == "BBB" && packets[2] == "CCC",
                            "包内容错误：" + string.Join(",", packets.ToArray()));
                    }
                }
            }
        }

        // ====================================================================
        // Comm 门面层：生命周期与状态机
        // ====================================================================

        private static void TestCommStateMachine()
        {
            var states = new List<CommState>();
            object gate = new object();

            using (var server = new TcpServerComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => { };
                server.OpenAsync().GetAwaiter().GetResult();
                Assert(server.Broadcast(new byte[] { 0x01 }) == 0, "无会话时广播应返回 0");

                using (var client = new TcpClientComm("127.0.0.1", server.LocalEndPoint.Port))
                {
                    client.StateChanged += (src, state) =>
                    {
                        lock (gate) { states.Add(state); }
                    };

                    client.OpenAsync().GetAwaiter().GetResult();
                    Assert(client.State == CommState.Open, "连接后状态应为 Open：" + client.State);

                    client.CloseAsync().GetAwaiter().GetResult();
                    Assert(client.State == CommState.Closed, "关闭后状态应为 Closed：" + client.State);

                    lock (gate)
                    {
                        Assert(states.Count == 3, "状态变化次数应为 3，实际 " + states.Count);
                        Assert(states[0] == CommState.Opening, "首个状态应为 Opening：" + states[0]);
                        Assert(states[1] == CommState.Open, "第二个状态应为 Open：" + states[1]);
                        Assert(states[2] == CommState.Closed, "第三个状态应为 Closed：" + states[2]);
                    }

                    bool sendRejected = false;
                    try
                    {
                        client.SendAsync(new byte[] { 0x01 }).GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException)
                    {
                        sendRejected = true;
                    }

                    Assert(sendRejected, "关闭后发送未抛出 InvalidOperationException");
                }

                // 监听器不再伪装成"单一对端发送"：未打开时广播被拒绝
                server.CloseAsync().GetAwaiter().GetResult();

                bool broadcastRejected = false;
                try
                {
                    server.Broadcast(new byte[] { 0x01 });
                }
                catch (InvalidOperationException)
                {
                    broadcastRejected = true;
                }

                Assert(broadcastRejected, "关闭后广播未抛出 InvalidOperationException");
            }

            // 打开失败应落到 Faulted 并抛出原始 SocketException
            int closedPort = GetFreeTcpPort();
            using (var unreachable = new TcpClientComm("127.0.0.1", closedPort))
            {
                unreachable.ConnectTimeout = 1000;

                Exception failure = null;
                try
                {
                    unreachable.OpenAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                Assert(failure != null, "连接不存在的端口未抛出异常");
                Assert(failure is SocketException, "连接失败异常类型错误：" + failure.GetType().Name);
                Assert(unreachable.State == CommState.Faulted, "打开失败后状态应为 Faulted：" + unreachable.State);
            }
        }

        private static void TestSessionViewLifecycle()
        {
            using (var server = new TcpServerComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                server.SessionAccepted += (srv, session) => { };
                server.OpenAsync().GetAwaiter().GetResult();

                using (var client = new TcpClientComm("127.0.0.1", server.LocalEndPoint.Port))
                {
                    client.OpenAsync().GetAwaiter().GetResult();

                    Assert(WaitUntil(() => server.SessionCount == 1, 5000), "接入后会话数未变为 1：" + server.SessionCount);

                    IReadOnlyCollection<TcpSessionComm> snapshot = server.Sessions;
                    Assert(snapshot.Count == 1, "Sessions 快照数量错误：" + snapshot.Count);

                    foreach (TcpSessionComm view in snapshot)
                    {
                        Assert(view.IsOpen, "会话视图未标记为 Open");
                        Assert(view.RemoteEndPoint != null, "会话视图缺少对端端点");
                        Assert(view.SessionId != Guid.Empty, "会话视图缺少会话 Id");
                    }

                    client.CloseAsync().GetAwaiter().GetResult();
                    Assert(WaitUntil(() => server.SessionCount == 0, 5000), "客户端断开后会话视图未被移除：" + server.SessionCount);
                }
            }
        }

        // ====================================================================
        // Comm 门面层：数据报
        // ====================================================================

        private static void TestUdpComm()
        {
            using (var receiver = new UdpComm(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var sender = new UdpComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var received = new ManualResetEventSlim(false);
                DatagramReceivedEventArgs datagram = null;

                receiver.DatagramReceived += (src, e) =>
                {
                    datagram = e;
                    received.Set();
                };

                receiver.OpenAsync().GetAwaiter().GetResult();
                sender.OpenAsync().GetAwaiter().GetResult();

                Assert(receiver.IsOpen, "UDP 未进入 Open 状态");
                Assert(receiver.LocalEndPoint.Port != 0, "UDP 端口未回填");
                Assert(receiver.PendingSendCount == 0, "初始待发送数据报数量应为 0：" + receiver.PendingSendCount);

                sender.SendToAsync(Encoding.ASCII.GetBytes("udp-comm"), receiver.LocalEndPoint)
                    .GetAwaiter().GetResult();

                Assert(received.Wait(5000), "5s 内未收到数据报");
                Assert(datagram != null, "数据报参数为空");
                Assert(Encoding.ASCII.GetString(datagram.Payload) == "udp-comm", "数据报内容错误");

                var remote = datagram.RemoteEndPoint as IPEndPoint;
                Assert(remote != null, "数据报来源端点类型错误");
                Assert(remote.Port == sender.LocalEndPoint.Port, "数据报来源端口错误：" + remote.Port);

                bool rejected = false;
                try
                {
                    sender.SendAsync(new byte[] { 0x01 }).GetAwaiter().GetResult();
                }
                catch (InvalidOperationException)
                {
                    rejected = true;
                }

                Assert(rejected, "未配置固定远端时 SendAsync 未抛出 InvalidOperationException");

                // ReplyAsync 以接收到的数据报来源端点回发
                var replyReceived = new ManualResetEventSlim(false);
                string replyText = null;
                sender.DatagramReceived += (src, e) =>
                {
                    replyText = Encoding.ASCII.GetString(e.Payload);
                    replyReceived.Set();
                };

                receiver.ReplyAsync(new UdpPacket(datagram.RemoteEndPoint, Encoding.ASCII.GetBytes("pong")))
                    .GetAwaiter().GetResult();

                Assert(replyReceived.Wait(5000), "应答数据报未送达");
                Assert(replyText == "pong", "应答内容错误：" + replyText);
            }
        }

        private static void TestUdpCommFixedRemote()
        {
            using (var receiver = new UdpComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                receiver.OpenAsync().GetAwaiter().GetResult();

                using (var sender = new UdpComm(new IPEndPoint(IPAddress.Loopback, 0), receiver.LocalEndPoint))
                {
                    var received = new ManualResetEventSlim(false);
                    string text = null;
                    receiver.DatagramReceived += (src, e) =>
                    {
                        text = Encoding.ASCII.GetString(e.Payload);
                        received.Set();
                    };

                    sender.OpenAsync().GetAwaiter().GetResult();
                    Assert(sender.RemoteEndPoint != null, "固定远端未生效");

                    sender.SendAsync(Encoding.ASCII.GetBytes("fixed")).GetAwaiter().GetResult();
                    Assert(received.Wait(5000), "5s 内未收到固定远端数据报");
                    Assert(text == "fixed", "固定远端数据报内容错误：" + text);
                }
            }
        }

        /// <summary>
        /// 门面层把固定远端作为构造参数，运行期切换只能"关闭 + 同端口重建"。
        /// 本用例验证这条路可行：本地端口可立即复用，重建后无参发送直达新对端。
        /// </summary>
        private static void TestUdpCommReopen()
        {
            using (var peer = new UdpComm(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                peer.OpenAsync().GetAwaiter().GetResult();

                var comm = new UdpComm(new IPEndPoint(IPAddress.Loopback, 0));
                comm.OpenAsync().GetAwaiter().GetResult();
                int port = comm.LocalEndPoint.Port;
                comm.Dispose();

                comm = new UdpComm(new IPEndPoint(IPAddress.Loopback, port), peer.LocalEndPoint);
                try
                {
                    comm.OpenAsync().GetAwaiter().GetResult();
                    Assert(comm.LocalEndPoint.Port == port, "重建后本地端口发生变化：" + comm.LocalEndPoint.Port);
                    Assert(comm.RemoteEndPoint != null, "重建后固定远端未生效");

                    var received = new ManualResetEventSlim(false);
                    string text = null;
                    peer.DatagramReceived += (src, e) =>
                    {
                        text = Encoding.ASCII.GetString(e.Payload);
                        received.Set();
                    };

                    comm.SendAsync(Encoding.ASCII.GetBytes("reopen")).GetAwaiter().GetResult();
                    Assert(received.Wait(5000), "重建后无参发送未送达");
                    Assert(text == "reopen", "重建后发送内容错误：" + text);
                }
                finally
                {
                    comm.Dispose();
                }
            }
        }

        // ====================================================================
        // Comm 门面层：请求-响应
        // ====================================================================
        private static void TestHttpComm()
        {
            using (var httpServer = new MiniHttpServer())
            {
                using (var comm = new HttpComm("http://127.0.0.1:" + httpServer.Port + "/"))
                {
                    bool rejected = false;
                    try
                    {
                        comm.GetAsync("ping").GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException)
                    {
                        rejected = true;
                    }

                    Assert(rejected, "未打开时请求未抛出 InvalidOperationException");

                    comm.OpenAsync().GetAwaiter().GetResult();
                    Assert(comm.IsOpen, "HTTP 未进入 Open 状态");
                    Assert(comm.BaseUrl.EndsWith("/"), "BaseUrl 未规范化：" + comm.BaseUrl);

                    byte[] getBody = comm.GetAsync("ping").GetAwaiter().GetResult();
                    Assert(getBody != null && getBody.Length > 0, "GET 响应为空");
                    Assert(Encoding.ASCII.GetString(getBody) == "OK", "GET 响应内容错误：" + Encoding.ASCII.GetString(getBody));

                    byte[] postBody = comm.PostAsync("echo", Encoding.ASCII.GetBytes("post-body")).GetAwaiter().GetResult();
                    Assert(Encoding.ASCII.GetString(postBody) == "post-body", "POST 响应不是回显：" + Encoding.ASCII.GetString(postBody));

                    comm.Expect100Continue = true;
                    byte[] putBody = comm.RequestAsync(HttpMethod.Put, "echo", Encoding.ASCII.GetBytes("put-body"))
                        .GetAwaiter().GetResult();
                    Assert(Encoding.ASCII.GetString(putBody) == "put-body", "自定义方法响应不是回显：" + Encoding.ASCII.GetString(putBody));

                    comm.CloseAsync().GetAwaiter().GetResult();
                    Assert(!comm.IsOpen, "HTTP 关闭后仍报告已打开");

                    rejected = false;
                    try
                    {
                        comm.GetAsync("ping").GetAwaiter().GetResult();
                    }
                    catch (InvalidOperationException)
                    {
                        rejected = true;
                    }

                    Assert(rejected, "关闭后请求未抛出 InvalidOperationException");
                }

                // 注入的 HttpClient 生命周期由调用方负责，HttpComm 释放后仍可继续使用
                using (var injected = new HttpClient())
                {
                    using (var comm = new HttpComm("http://127.0.0.1:" + httpServer.Port, null, injected))
                    {
                        comm.OpenAsync().GetAwaiter().GetResult();
                        byte[] body = comm.GetAsync("ping").GetAwaiter().GetResult();
                        Assert(Encoding.ASCII.GetString(body) == "OK", "注入 HttpClient 后请求失败");
                    }

                    using (HttpResponseMessage response = injected
                        .GetAsync("http://127.0.0.1:" + httpServer.Port + "/ping").GetAwaiter().GetResult())
                    {
                        Assert(response.IsSuccessStatusCode, "注入的 HttpClient 被意外释放");
                    }
                }
            }
        }

        // ====================================================================
        // Comm 门面层：重连策略
        // ====================================================================

        private static void TestReconnectManager()
        {
            var server = new TcpServerComm(new IPEndPoint(IPAddress.Loopback, 0));
            try
            {
                server.SessionAccepted += (srv, session) => session.DataReceived += (src, e) => SendQuietly(session, e.Data);
                server.OpenAsync().GetAwaiter().GetResult();

                var comm = new TcpClientComm("127.0.0.1", server.LocalEndPoint.Port);
                using (var manager = new ReconnectManager(comm))
                {
                    manager.InitialDelay = 100;
                    manager.MaxDelay = 500;
                    manager.ReconnectDelay = 100;

                    int connectedCount = 0;
                    manager.Connected += (s, e) => Interlocked.Increment(ref connectedCount);

                    manager.StartAsync().GetAwaiter().GetResult();
                    Assert(manager.IsRunning, "管理器未进入运行状态");
                    Assert(comm.IsOpen, "管理器未完成首次连接");
                    Assert(manager.AttemptCount == 0, "首次连接成功后尝试次数未归零");

                    server.CloseAsync().GetAwaiter().GetResult();
                    Assert(WaitUntil(() => !comm.IsOpen, 5000), "断线后状态未回落到 Closed");

                    server.OpenAsync().GetAwaiter().GetResult();
                    Assert(WaitUntil(() => comm.IsOpen, 10000), "10s 内未自动重连");

                    var received = new ManualResetEventSlim(false);
                    byte[] echo = null;
                    comm.DataReceived += (src, e) =>
                    {
                        echo = e.Data;
                        received.Set();
                    };

                    comm.SendAsync(Encoding.ASCII.GetBytes("again")).GetAwaiter().GetResult();
                    Assert(received.Wait(5000), "重连后未收到回显");
                    Assert(echo != null && Encoding.ASCII.GetString(echo) == "again", "重连后回显内容错误");
                    Assert(connectedCount >= 2, "重连成功事件未触发：" + connectedCount);
                }
            }
            finally
            {
                server.Dispose();
            }
        }

        private static void TestReconnectManagerGivesUp()
        {
            int closedPort = GetFreeTcpPort();

            var comm = new TcpClientComm("127.0.0.1", closedPort);
            comm.ConnectTimeout = 1000;

            using (var manager = new ReconnectManager(comm))
            {
                manager.InitialDelay = 50;
                manager.MaxDelay = 100;
                manager.ReconnectDelay = 0;
                manager.MaxAttempts = 3;

                int failures = 0;
                manager.ConnectFailed += (s, e) => Interlocked.Increment(ref failures);

                Exception failure = null;
                try
                {
                    manager.StartAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                Assert(failure != null, "重试耗尽后 StartAsync 未抛出异常");
                Assert(manager.AttemptCount == 3, "尝试次数错误：" + manager.AttemptCount);
                Assert(failures == 3, "失败事件次数错误：" + failures);
                Assert(!comm.IsOpen, "重试耗尽后仍报告已打开");
            }
        }

        // ====================================================================
        // 辅助方法
        // ====================================================================

        /// <summary>门面层发送为"入队即完成"，测试中直接等待完成；异常一律忽略，避免干扰断言。</summary>
        private static void SendQuietly(TcpSessionComm session, byte[] data)
        {
            try
            {
                session.SendAsync(data).GetAwaiter().GetResult();
            }
            catch (Exception)
            {
            }
        }

        private static bool WaitUntil(Func<bool> condition, int timeoutMilliseconds)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMilliseconds)
            {
                if (condition()) return true;
                Thread.Sleep(20);
            }

            return condition();
        }

        private static int GetFreeTcpPort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }

        private static int GetFreeUdpPort()
        {
            using (var probe = new UdpEndpoint(new IPEndPoint(IPAddress.Any, 0)))
            {
                probe.Open();
                return probe.LocalEndPoint.Port;
            }
        }

        private static byte[] CreatePayload(int size, int seed)
        {
            var data = new byte[size];
            var random = new Random(seed);
            random.NextBytes(data);
            return data;
        }

        private static string Hash(byte[] data)
        {
            using (var md5 = MD5.Create())
            {
                return BitConverter.ToString(md5.ComputeHash(data));
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Run(string name, Action test)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                test();
                Console.WriteLine("[通过] " + name + " (" + watch.ElapsedMilliseconds + " ms)");
            }
            catch (Exception ex)
            {
                _failures++;
                Console.WriteLine("[失败] " + name + "：" + ex.Message);
            }
        }

        /// <summary>
        /// 极简 HTTP 服务端，仅用于验证 HttpComm：读到请求体就原样回显，无请求体时返回 "OK"。
        /// 自行解析请求头以避开 HttpListener 在非管理员下的 URL ACL 限制。
        /// </summary>
        private sealed class MiniHttpServer : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly Thread _thread;
            private volatile bool _stopped;

            internal MiniHttpServer()
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Start();

                _thread = new Thread(AcceptLoop);
                _thread.IsBackground = true;
                _thread.Start();
            }

            internal int Port
            {
                get { return ((IPEndPoint)_listener.LocalEndpoint).Port; }
            }

            public void Dispose()
            {
                _stopped = true;

                try
                {
                    _listener.Stop();
                }
                catch (Exception)
                {
                }
            }

            private void AcceptLoop()
            {
                while (!_stopped)
                {
                    Socket socket;
                    try
                    {
                        socket = _listener.AcceptSocket();
                    }
                    catch (Exception)
                    {
                        return;
                    }

                    try
                    {
                        Handle(socket);
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        try
                        {
                            socket.Close();
                        }
                        catch (Exception)
                        {
                        }
                    }
                }
            }

            private static void Handle(Socket socket)
            {
                var stream = new NetworkStream(socket, false);

                // 逐字节读到空行，拿到完整请求头
                var buffer = new List<byte>();
                var one = new byte[1];
                while (true)
                {
                    int read = stream.Read(one, 0, 1);
                    if (read <= 0) return;

                    buffer.Add(one[0]);
                    int count = buffer.Count;
                    if (count >= 4 &&
                        buffer[count - 4] == 13 && buffer[count - 3] == 10 &&
                        buffer[count - 2] == 13 && buffer[count - 1] == 10)
                    {
                        break;
                    }
                }

                string headers = Encoding.ASCII.GetString(buffer.ToArray());
                int contentLength = 0;
                bool expectContinue = false;

                foreach (string line in headers.Split(new string[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int separator = line.IndexOf(':');
                    if (separator <= 0) continue;

                    string name = line.Substring(0, separator).Trim();
                    string value = line.Substring(separator + 1).Trim();

                    if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(value, out contentLength);
                    }
                    else if (name.Equals("Expect", StringComparison.OrdinalIgnoreCase) &&
                             value.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        expectContinue = true;
                    }
                }

                if (expectContinue)
                {
                    byte[] cont = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(cont, 0, cont.Length);
                    stream.Flush();
                }

                byte[] body = new byte[contentLength];
                int received = 0;
                while (received < contentLength)
                {
                    int read = stream.Read(body, received, contentLength - received);
                    if (read <= 0) break;
                    received += read;
                }

                byte[] payload = received > 0
                    ? body
                    : Encoding.ASCII.GetBytes("OK");

                byte[] head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: " + payload.Length + "\r\n" +
                    "Connection: close\r\n\r\n");

                stream.Write(head, 0, head.Length);
                if (payload.Length > 0) stream.Write(payload, 0, payload.Length);
                stream.Flush();
            }
        }
    }
}
