using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Jory.Communication.Buffers;
using Jory.Communication.Logging;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// 已建立的 TCP 会话：负责异步收发、粘包解析与关闭通知。
    /// 接收与发送各自串行：接收循环同一时刻只有一个在途 ReceiveAsync，发送队列同一时刻只有一个在途 SendAsync。
    /// 发送队列设有高低水位，积压超过 <see cref="MaxPendingSendBytes"/> 时 <see cref="Send(byte[], int, int)"/>
    /// 返回 false 并触发 <see cref="BackpressureChanged"/>，降到低水位后恢复可写。
    /// </summary>
    public class TcpSession : IDisposable, ISocketOperationOwner
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(TcpSession));

        /// <summary>单次接收申请缓冲区的默认字节数</summary>
        public const int DefaultReceiveBufferSize = 8192;

        /// <summary>发送队列积压的默认上限字节数</summary>
        public const int DefaultMaxPendingSendBytes = 4 * 1024 * 1024;

        /// <summary>会话独占的已连接套接字，关闭与释放由本类负责</summary>
        private readonly Socket _socket;

        /// <summary>接收参数对象来源；_ownsPool 为 true 时由本类释放</summary>
        private readonly SocketAsyncEventArgsPool _pool;

        /// <summary>是否由本类创建 _pool，决定 Dispose 时是否释放该池</summary>
        private readonly bool _ownsPool;

        /// <summary>分包器，可为 null；生命周期由调用方持有，本类不释放</summary>
        private readonly IPacketReader _packetReader;

        /// <summary>单次接收申请字节数，构造时校验为正数</summary>
        private readonly int _receiveBufferSize;

        /// <summary>保护发送队列与当前发送块状态的同步对象</summary>
        private readonly object _sendSync = new object();

        /// <summary>待发送负载队列，入队时已拷贝进池租缓冲，出队顺序即发送顺序</summary>
        private readonly Queue<SendChunk> _sendQueue = new Queue<SendChunk>();

        /// <summary>发送专用参数对象，全程复用，避免每包新建</summary>
        private readonly SocketAsyncEventArgs _sendArgs;

        /// <summary>正在发送的池租缓冲，null 表示需要从队列取下一块</summary>
        private byte[] _sendingBuffer;

        /// <summary>_sendingBuffer 中有效负载字节数，池租缓冲可能长于负载</summary>
        private int _sendingLength;

        /// <summary>_sendingBuffer 中已确认发出的字节数，用于续发部分发送的剩余部分</summary>
        private int _sendingOffset;

        /// <summary>关闭时仍由内核占用的发送缓冲，待完成回调回收进池，避免提前复用</summary>
        private byte[] _abandonedSendingBuffer;

        /// <summary>积压字节数，含正在发送的一块；仅在 _sendSync 下读写</summary>
        private long _pendingSendBytes;

        /// <summary>当前是否可接受新数据，受高低水位控制；仅在 _sendSync 下读写</summary>
        private bool _writable = true;

        /// <summary>积压上限字节数，仅在 _sendSync 下读写</summary>
        private int _maxPendingSendBytes = DefaultMaxPendingSendBytes;

        /// <summary>发送循环运行标记，true 表示已有线程在驱动 SendLoop</summary>
        private bool _sending;

        /// <summary>发送在途标记，1 表示已提交 SendAsync 尚未回调完成</summary>
        private int _sendInFlight;

        /// <summary>接收循环运行标记，1 表示已有在途 ReceiveAsync 或正在接收循环内</summary>
        private int _receiveActive;

        /// <summary>关闭标记，0 为未关闭、1 为已关闭；置位后收发均拒绝新操作</summary>
        private int _closed;

        /// <summary>释放标记，0 为未释放、1 为已释放</summary>
        private int _disposed;

        /// <param name="socket">已连接的 Socket，所有权转移给会话</param>
        /// <param name="pool">接收缓冲区对象池；为 null 时由会话创建并负责释放</param>
        /// <param name="packetReader">分包器；由调用方持有生命周期，会话不释放</param>
        /// <param name="receiveBufferSize">单次接收缓冲区字节数</param>
        /// <param name="noDelay">是否禁用 Nagle 算法（关闭后小包可立即发出，代价是增加报文头开销）</param>
        /// <exception cref="ArgumentNullException"><paramref name="socket"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="receiveBufferSize"/> 小于等于 0</exception>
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

        /// <summary>对端地址；套接字已断开导致查询失败时为 null</summary>
        public EndPoint RemoteEndPoint { get; private set; }

        /// <summary>本端地址；查询失败时为 null</summary>
        public EndPoint LocalEndPoint { get; private set; }

        /// <summary>最后一次收发成功的 UTC 时间</summary>
        public DateTime LastActiveTime { get; private set; }

        /// <summary>分包器，未设置时为 null，此时只触发 <see cref="DataReceived"/></summary>
        public IPacketReader PacketReader => _packetReader;

        /// <summary>会话是否已关闭</summary>
        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        /// <summary>待发送队列中的负载数量，不含正在发送的一块</summary>
        public int PendingSendCount
        {
            get { lock (_sendSync) { return _sendQueue.Count; } }
        }

        /// <summary>积压字节数，含队列与正在发送的一块</summary>
        public long PendingSendBytes
        {
            get { lock (_sendSync) { return _pendingSendBytes; } }
        }

        /// <summary>
        /// 发送队列积压上限字节数，超过后 Send 返回 false 并进入背压状态。
        /// 该值须不小于单条消息长度，否则超长消息会被永久拒绝。
        /// </summary>
        /// <exception cref="ArgumentOutOfRangeException">值小于等于 0</exception>
        public int MaxPendingSendBytes
        {
            get { lock (_sendSync) { return _maxPendingSendBytes; } }
            set
            {
                if (value <= 0) throw new ArgumentOutOfRangeException(nameof(value));

                lock (_sendSync) { _maxPendingSendBytes = value; }
            }
        }

        /// <summary>当前是否可接受新数据；会话已关闭或处于背压期间为 false</summary>
        public bool IsWritable
        {
            get
            {
                if (IsClosed) return false;
                lock (_sendSync) { return _writable; }
            }
        }

        /// <summary>调用方附加的业务数据，会话关闭时不释放其异常处理责任</summary>
        public object Tag { get; set; }

        /// <summary>收到原始数据块（按实际接收长度拷贝）时触发</summary>
        public event Action<TcpSession, byte[]> DataReceived;

        /// <summary>分包器解析出一个及以上完整包时触发</summary>
        public event Action<TcpSession, IList<byte[]>> PacketsReceived;

        /// <summary>会话关闭时触发，参数为关闭原因；对端正常关闭或主动关闭时为 null</summary>
        public event Action<TcpSession, Exception> Closed;

        /// <summary>收发或用户回调异常时触发，会话可能仍然可用</summary>
        public event Action<TcpSession, Exception> Error;

        /// <summary>可写状态变化时触发，参数为当前是否可写（true 表示积压已回落到低水位）</summary>
        public event Action<TcpSession, bool> BackpressureChanged;

        /// <summary>
        /// 启动接收循环。重复调用无副作用；会话已关闭时直接返回。
        /// </summary>
        public void Start()
        {
            if (IsClosed) return;
            if (Interlocked.CompareExchange(ref _receiveActive, 1, 0) != 0) return;
            ReceiveLoop();
        }

        /// <summary>发送整段字节</summary>
        /// <param name="data">待发送数据，不可为 null</param>
        /// <returns>已入队为 true；会话已关闭、数据为空或积压超限时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        public bool Send(byte[] data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            return Send(data, 0, data.Length);
        }

        /// <summary>
        /// 入队发送并在当前线程驱动发送循环。数据被拷贝进池租缓冲，调用方可立即复用源缓冲区。
        /// </summary>
        /// <param name="data">源缓冲区</param>
        /// <param name="offset">起始偏移</param>
        /// <param name="count">发送字节数</param>
        /// <returns>已入队为 true；count 为 0、会话已关闭或积压超过上限时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="data"/> 为 null</exception>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> 或 <paramref name="count"/> 越界</exception>
        /// <remarks>
        /// 入队成功不代表已送达，投递失败通过 <see cref="Closed"/> 上报。
        /// 返回 false 且会话未关闭表示触发背压，应稍后重试。
        /// </remarks>
        public bool Send(byte[] data, int offset, int count)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (offset < 0 || offset > data.Length) throw new ArgumentOutOfRangeException(nameof(offset));
            if (count < 0 || count > data.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
            if (count == 0) return false;
            if (IsClosed) return false;

            byte[] payload = ByteArrayPool.Shared.Rent(count);
            Buffer.BlockCopy(data, offset, payload, 0, count);

            bool accepted;
            bool driveLoop = false;
            bool notify = false;

            lock (_sendSync)
            {
                if (IsClosed)
                {
                    ByteArrayPool.Shared.Return(payload);
                    return false;
                }

                if (_pendingSendBytes + count > _maxPendingSendBytes)
                {
                    ByteArrayPool.Shared.Return(payload);
                    accepted = false;

                    if (_writable)
                    {
                        _writable = false;
                        notify = true;
                    }
                }
                else
                {
                    _pendingSendBytes += count;
                    _sendQueue.Enqueue(new SendChunk(payload, count));
                    accepted = true;

                    if (!_sending)
                    {
                        _sending = true;
                        driveLoop = true;
                    }
                }
            }

            if (notify) RaiseBackpressure(false);
            if (!accepted) return false;

            if (driveLoop) SendLoop();
            return true;
        }

        /// <summary>主动关闭会话，关闭原因按 null 处理；重复调用无副作用</summary>
        public void Close()
        {
            CloseInternal(null);
        }

        /// <summary>关闭会话并释放发送参数对象、自有缓冲区池</summary>
        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        /// <summary>释放实现，非托管资源随 Socket 关闭一并回收</summary>
        /// <param name="disposing">为 true 表示由 Dispose 调用；false 时不做处理</param>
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
                    _log.Warn(ex, "释放发送参数异常");
                }
            }

            if (_ownsPool) _pool.Dispose();

            Tag = null;
            DataReceived = null;
            PacketsReceived = null;
            Closed = null;
            Error = null;
            BackpressureChanged = null;
        }

        /// <summary>数据块回调入口，子类可拦截</summary>
        /// <param name="data">本次接收的数据副本</param>
        protected virtual void OnDataReceived(byte[] data)
        {
            DataReceived?.Invoke(this, data);
        }

        /// <summary>完整包回调入口，子类可拦截</summary>
        /// <param name="packets">分包器本次解析出的完整包</param>
        protected virtual void OnPacketsReceived(IList<byte[]> packets)
        {
            PacketsReceived?.Invoke(this, packets);
        }

        /// <summary>
        /// 接收完成回调：处理数据后决定是否继续接收。
        /// 非 Receive 操作（如会话池误用）直接归还参数，不再续接接收。
        /// </summary>
        /// <param name="args">已完成的接收参数对象</param>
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

        /// <summary>
        /// 接收驱动循环：租赁参数、提交 ReceiveAsync，同步完成则就地处理并继续。
        /// 异步挂起时退出循环，由完成回调续接，从而保证同一时刻只有一个在途接收。
        /// </summary>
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

        /// <summary>处理一次接收结果：错误与非零字节数判定、更新活动时间、分发原始数据与完整包</summary>
        /// <param name="args">已完成的接收参数对象</param>
        /// <returns>会话可继续接收时为 true；已关闭或出错返回 false</returns>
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

        /// <summary>
        /// 发送驱动循环：取队首负载，从已发送偏移处提交 SendAsync。
        /// 异步挂起时退出，由 OnSendCompleted 续接；保持单在途发送以保证顺序。
        /// </summary>
        private void SendLoop()
        {
            while (true)
            {
                byte[] payload;
                int offset;
                int count;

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

                        SendChunk chunk = _sendQueue.Dequeue();
                        _sendingBuffer = chunk.Buffer;
                        _sendingLength = chunk.Length;
                        _sendingOffset = 0;
                    }

                    payload = _sendingBuffer;
                    offset = _sendingOffset;
                    count = _sendingLength - offset;
                }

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

        /// <summary>发送完成回调，清除在途标记后续接发送循环</summary>
        /// <param name="sender">发送参数对象</param>
        /// <param name="args">已完成的发送参数对象</param>
        private void OnSendCompleted(object sender, SocketAsyncEventArgs args)
        {
            Volatile.Write(ref _sendInFlight, 0);

            // 关闭后参数对象可能已释放，完成回调只做状态回收
            if (IsClosed)
            {
                byte[] abandoned = null;
                lock (_sendSync)
                {
                    abandoned = _abandonedSendingBuffer;
                    _abandonedSendingBuffer = null;
                }

                // 内核已结束使用缓冲，此时回收进池才安全
                if (abandoned != null) ByteArrayPool.Shared.Return(abandoned);
                return;
            }

            if (!ProcessSend()) return;
            SendLoop();
        }

        /// <summary>处理一次发送结果：推进已发送偏移，整块发完则回收缓冲并检查低水位</summary>
        /// <returns>可继续发送时为 true；出错已关闭返回 false</returns>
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

            byte[] completed = null;
            bool notify = false;

            lock (_sendSync)
            {
                _sendingOffset += sent;
                if (_sendingBuffer != null && _sendingOffset >= _sendingLength)
                {
                    completed = _sendingBuffer;
                    _pendingSendBytes -= _sendingLength;
                    if (_pendingSendBytes < 0) _pendingSendBytes = 0;

                    _sendingBuffer = null;
                    _sendingLength = 0;
                    _sendingOffset = 0;

                    if (!_writable && _pendingSendBytes <= _maxPendingSendBytes / 2)
                    {
                        _writable = true;
                        notify = true;
                    }
                }
            }

            if (completed != null) ByteArrayPool.Shared.Return(completed);
            if (notify) RaiseBackpressure(true);

            return true;
        }

        /// <summary>
        /// 关闭会话并清理发送队列，仅在首次调用时生效。
        /// Shutdown 与 Close 的异常均被吞掉或降级为警告，保证 Closed 事件最终触发一次。
        /// </summary>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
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
                _log.Warn(ex, "关闭 Socket 异常");
            }

            lock (_sendSync)
            {
                ResetSendState();
            }

            RaiseClosed(reason);
        }

        /// <summary>
        /// 清空待发送队列并复位发送状态，调用方需持有 _sendSync。
        /// 队列中的池租缓冲立即回收；正在发送的一块若仍在途，交由完成回调回收。
        /// </summary>
        private void ResetSendState()
        {
            byte[] current = _sendingBuffer;
            _sendingBuffer = null;
            _sendingLength = 0;
            _sendingOffset = 0;

            if (current != null)
            {
                if (Volatile.Read(ref _sendInFlight) != 0) _abandonedSendingBuffer = current;
                else ByteArrayPool.Shared.Return(current);
            }

            while (_sendQueue.Count > 0)
            {
                ByteArrayPool.Shared.Return(_sendQueue.Dequeue().Buffer);
            }

            _sending = false;
            _pendingSendBytes = 0;
            _writable = true;
        }

        /// <summary>触发数据块事件，订阅者异常转投 Error 事件</summary>
        /// <param name="data">本次接收的数据副本</param>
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

        /// <summary>触发完整包事件，订阅者异常转投 Error 事件</summary>
        /// <param name="packets">本次解析出的完整包</param>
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

        /// <summary>触发关闭事件，回调自身异常仅写错误日志</summary>
        /// <param name="reason">关闭原因，正常关闭为 null</param>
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
                _log.Error(ex, "会话关闭回调异常");
            }
        }

        /// <summary>触发可写状态变化事件，订阅者异常转投 Error 事件</summary>
        /// <param name="writable">当前是否可写</param>
        private void RaiseBackpressure(bool writable)
        {
            var handler = BackpressureChanged;
            if (handler == null) return;

            try
            {
                handler(this, writable);
            }
            catch (Exception ex)
            {
                RaiseError(ex);
            }
        }

        /// <summary>触发错误事件；无订阅者时降级为警告日志</summary>
        /// <param name="ex">待上报异常</param>
        private void RaiseError(Exception ex)
        {
            var handler = Error;
            if (handler == null)
            {
                _log.Warn(ex, "会话异常未被处理");
                return;
            }

            try
            {
                handler(this, ex);
            }
            catch (Exception inner)
            {
                _log.Error(inner, "会话错误回调异常");
            }
        }

        /// <summary>应用 Nagle 开关，失败仅记录警告而不中断会话建立</summary>
        /// <param name="noDelay">为 true 时禁用 Nagle</param>
        private void ApplySocketOptions(bool noDelay)
        {
            try
            {
                _socket.NoDelay = noDelay;
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "设置 NoDelay 失败");
            }
        }

        /// <summary>发送队列元素：池租缓冲与其中的有效负载长度</summary>
        private struct SendChunk
        {
            /// <summary>池租缓冲</summary>
            internal readonly byte[] Buffer;

            /// <summary>缓冲中有效负载字节数</summary>
            internal readonly int Length;

            /// <summary>创建发送块</summary>
            /// <param name="buffer">池租缓冲</param>
            /// <param name="length">有效负载字节数</param>
            internal SendChunk(byte[] buffer, int length)
            {
                Buffer = buffer;
                Length = length;
            }
        }

        /// <summary>
        /// 查询套接字端点，套接字已关闭或未连接时返回 null 而不抛异常。
        /// </summary>
        /// <param name="socket">目标套接字</param>
        /// <param name="local">为 true 取本端地址，为 false 取对端地址</param>
        /// <returns>对应端点；查询失败返回 null</returns>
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
