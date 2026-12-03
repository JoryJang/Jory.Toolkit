using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 已建立的 TCP 会话：负责异步收发、粘包解析与关闭通知。
    /// 接收与发送各自串行：接收循环同一时刻只有一个在途 ReceiveAsync，发送队列同一时刻只有一个在途 SendAsync。
    /// </summary>
    public class TcpSession : IDisposable, ISocketOperationOwner
    {
        public const int DefaultReceiveBufferSize = 8192;

        private readonly Socket _socket;
        private readonly SocketAsyncEventArgsPool _pool;
        private readonly bool _ownsPool;
        private readonly IPacketReader _packetReader;
        private readonly int _receiveBufferSize;

        private readonly object _sendSync = new object();
        private readonly Queue<byte[]> _sendQueue = new Queue<byte[]>();
        private readonly SocketAsyncEventArgs _sendArgs;

        private byte[] _sendingBuffer;
        private int _sendingOffset;
        private bool _sending;
        private int _sendInFlight;

        private int _receiveActive;
        private int _closed;
        private int _disposed;

        /// <param name="socket">已连接的 Socket，所有权转移给会话</param>
        /// <param name="pool">接收缓冲区对象池；为 null 时由会话创建并负责释放</param>
        /// <param name="packetReader">分包器；由调用方持有生命周期，会话不释放</param>
        /// <param name="receiveBufferSize">单次接收缓冲区字节数</param>
        /// <param name="noDelay">是否禁用 Nagle 算法（关闭后小包可立即发出，代价是增加报文头开销）</param>
        public TcpSession(
            Socket socket,
            SocketAsyncEventArgsPool pool = null,
            IPacketReader packetReader = null,
            int receiveBufferSize = DefaultReceiveBufferSize,
            bool noDelay = true)
        {
            if (socket == null) throw new ArgumentNullException(nameof(socket));
            if (receiveBufferSize <= 0) throw new ArgumentOutOfRangeException(nameof(receiveBufferSize));

            _socket = socket;
            _receiveBufferSize = receiveBufferSize;
            _packetReader = packetReader;
            _ownsPool = pool == null;
            _pool = pool ?? new SocketAsyncEventArgsPool(receiveBufferSize);

            Id = Guid.NewGuid();
            RemoteEndPoint = GetEndPoint(socket, false);
            LocalEndPoint = GetEndPoint(socket, true);
            LastActiveTime = DateTime.UtcNow;

            _sendArgs = new SocketAsyncEventArgs();
            _sendArgs.Completed += OnSendCompleted;

            ApplySocketOptions(noDelay);

            if (_packetReader != null) _packetReader.Reset();
        }

        /// <summary>会话唯一标识</summary>
        public Guid Id { get; }

        /// <summary>底层 Socket，仅用于查询选项等高级场景，不应用于收发</summary>
        public Socket Socket => _socket;

        public EndPoint RemoteEndPoint { get; private set; }

        public EndPoint LocalEndPoint { get; private set; }

        /// <summary>最后一次收发成功的 UTC 时间</summary>
        public DateTime LastActiveTime { get; private set; }

        /// <summary>分包器，未设置时为 null，此时只触发 <see cref="DataReceived"/></summary>
        public IPacketReader PacketReader => _packetReader;

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        /// <summary>待发送队列中的负载数量，不含正在发送的一块</summary>
        public int PendingSendCount
        {
            get { lock (_sendSync) { return _sendQueue.Count; } }
        }

        public object Tag { get; set; }

        /// <summary>收到原始数据块（按实际接收长度拷贝）时触发</summary>
        public event Action<TcpSession, byte[]> DataReceived;

        /// <summary>分包器解析出一个及以上完整包时触发</summary>
        public event Action<TcpSession, IList<byte[]>> PacketsReceived;

        /// <summary>会话关闭时触发，参数为关闭原因；对端正常关闭或主动关闭时为 null</summary>
        public event Action<TcpSession, Exception> Closed;

        /// <summary>收发或用户回调异常时触发，会话可能仍然可用</summary>
        public event Action<TcpSession, Exception> Error;

        /// <summary>
        /// 启动接收循环。重复调用无副作用；会话已关闭时直接返回。
        /// </summary>
        public void Start()
        {
            if (IsClosed) return;
            if (Interlocked.CompareExchange(ref _receiveActive, 1, 0) != 0) return;
            ReceiveLoop();
        }

        public bool Send(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length);
        }

        /// <summary>
        /// 入队发送并在当前线程驱动发送循环。数据被拷贝，调用方可立即复用缓冲区。
        /// </summary>
        public bool Send(byte[] data, int offset, int count)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > data.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return false;
            if (IsClosed) return false;

            byte[] payload = new byte[count];
            Buffer.BlockCopy(data, offset, payload, 0, count);

            lock (_sendSync)
            {
                if (IsClosed) return false;
                _sendQueue.Enqueue(payload);
                if (_sending) return true;
                _sending = true;
            }

            SendLoop();
            return true;
        }

        public void Close()
        {
            CloseInternal(null);
        }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (!disposing) return;

            CloseInternal(null);

            _sendArgs.Completed -= OnSendCompleted;
            if (Volatile.Read(ref _sendInFlight) == 0)
            {
                try
                {
                    _sendArgs.Dispose();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning("释放发送参数异常：{0}", ex.Message);
                }
            }

            if (_ownsPool) _pool.Dispose();

            Tag = null;
            DataReceived = null;
            PacketsReceived = null;
            Closed = null;
            Error = null;
        }

        /// <summary>数据块回调入口，子类可拦截</summary>
        protected virtual void OnDataReceived(byte[] data)
        {
            DataReceived?.Invoke(this, data);
        }

        /// <summary>完整包回调入口，子类可拦截</summary>
        protected virtual void OnPacketsReceived(IList<byte[]> packets)
        {
            PacketsReceived?.Invoke(this, packets);
        }

        void ISocketOperationOwner.OnSocketOperationCompleted(SocketAsyncEventArgs args)
        {
            if (args.LastOperation != SocketAsyncOperation.Receive)
            {
                _pool.Return(args);
                return;
            }

            bool keepRunning = ProcessReceive(args);
            _pool.Return(args);

            if (!keepRunning || IsClosed)
            {
                Interlocked.Exchange(ref _receiveActive, 0);
                return;
            }

            ReceiveLoop();
        }

        private void ReceiveLoop()
        {
            while (!IsClosed)
            {
                SocketAsyncEventArgs args;
                try
                {
                    args = _pool.Rent(this, _receiveBufferSize);
                }
                catch (Exception ex)
                {
                    CloseInternal(ex);
                    return;
                }

                bool pending;
                try
                {
                    pending = _socket.ReceiveAsync(args);
                }
                catch (Exception ex)
                {
                    _pool.Return(args);
                    CloseInternal(ex);
                    return;
                }

                if (pending) return;

                bool keepRunning = ProcessReceive(args);
                _pool.Return(args);
                if (!keepRunning) return;
            }
        }

        private bool ProcessReceive(SocketAsyncEventArgs args)
        {
            if (args.SocketError != SocketError.Success)
            {
                CloseInternal(new SocketException((int)args.SocketError));
                return false;
            }

            int count = args.BytesTransferred;
            if (count == 0)
            {
                CloseInternal(null);
                return false;
            }

            LastActiveTime = DateTime.UtcNow;

            try
            {
                if (DataReceived != null)
                {
                    byte[] copy = new byte[count];
                    Buffer.BlockCopy(args.Buffer, args.Offset, copy, 0, count);
                    RaiseDataReceived(copy);
                }

                if (_packetReader != null)
                {
                    IList<byte[]> packets = _packetReader.TryReadPackets(args.Buffer, args.Offset, count);
                    if (packets != null && packets.Count > 0) RaisePacketsReceived(packets);
                }
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }

            return true;
        }

        private void SendLoop()
        {
            while (true)
            {
                byte[] payload;
                int offset;

                lock (_sendSync)
                {
                    if (IsClosed)
                    {
                        ResetSendState();
                        return;
                    }

                    if (_sendingBuffer == null)
                    {
                        if (_sendQueue.Count == 0)
                        {
                            _sending = false;
                            return;
                        }

                        _sendingBuffer = _sendQueue.Dequeue();
                        _sendingOffset = 0;
                    }

                    payload = _sendingBuffer;
                    offset = _sendingOffset;
                }

                int count = payload.Length - offset;
                _sendArgs.SetBuffer(payload, offset, count);

                bool pending;
                try
                {
                    Volatile.Write(ref _sendInFlight, 1);
                    pending = _socket.SendAsync(_sendArgs);
                }
                catch (Exception ex)
                {
                    Volatile.Write(ref _sendInFlight, 0);
                    CloseInternal(ex);
                    return;
                }

                if (pending) return;

                Volatile.Write(ref _sendInFlight, 0);
                if (!ProcessSend()) return;
            }
        }

        private void OnSendCompleted(object sender, SocketAsyncEventArgs args)
        {
            Volatile.Write(ref _sendInFlight, 0);

            // 关闭后参数对象可能已释放，完成回调只做状态回收
            if (IsClosed) return;
            if (!ProcessSend()) return;
            SendLoop();
        }

        private bool ProcessSend()
        {
            if (_sendArgs.SocketError != SocketError.Success)
            {
                CloseInternal(new SocketException((int)_sendArgs.SocketError));
                return false;
            }

            int sent = _sendArgs.BytesTransferred;
            if (sent <= 0)
            {
                CloseInternal(new SocketException((int)SocketError.ConnectionReset));
                return false;
            }

            LastActiveTime = DateTime.UtcNow;

            lock (_sendSync)
            {
                _sendingOffset += sent;
                if (_sendingBuffer != null && _sendingOffset >= _sendingBuffer.Length)
                {
                    _sendingBuffer = null;
                    _sendingOffset = 0;
                }
            }

            return true;
        }

        private void CloseInternal(Exception reason)
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;

            Interlocked.Exchange(ref _receiveActive, 0);

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
            catch (Exception)
            {
            }

            try
            {
                _socket.Close();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("关闭 Socket 异常：{0}", ex.Message);
            }

            lock (_sendSync)
            {
                ResetSendState();
            }

            RaiseClosed(reason);
        }

        private void ResetSendState()
        {
            _sendQueue.Clear();
            _sendingBuffer = null;
            _sendingOffset = 0;
            _sending = false;
        }

        private void RaiseDataReceived(byte[] data)
        {
            try
            {
                OnDataReceived(data);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        private void RaisePacketsReceived(IList<byte[]> packets)
        {
            try
            {
                OnPacketsReceived(packets);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        private void RaiseClosed(Exception reason)
        {
            var handler = Closed;
            if (handler == null) return;

            try
            {
                handler(this, reason);
            }
            catch (Exception ex)
            {
                Trace.TraceError("会话关闭回调异常：{0}", ex);
            }
        }

        private void RaiseError(Exception ex)
        {
            var handler = Error;
            if (handler == null)
            {
                Trace.TraceWarning("会话异常未被处理：{0}", ex);
                return;
            }

            try
            {
                handler(this, ex);
            }
            catch (Exception inner)
            {
                Trace.TraceError("会话错误回调异常：{0}", inner);
            }
        }

        private void ApplySocketOptions(bool noDelay)
        {
            try
            {
                _socket.NoDelay = noDelay;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("设置 NoDelay 失败：{0}", ex.Message);
            }
        }

        /// <summary>
        /// 
        /// </summary>
        /// <param name="socket"></param>
        /// <param name="local"></param>
        /// <returns></returns>
        private static EndPoint GetEndPoint(Socket socket, bool local)
        {
            try
            {
                return local ? socket.LocalEndPoint : socket.RemoteEndPoint;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
