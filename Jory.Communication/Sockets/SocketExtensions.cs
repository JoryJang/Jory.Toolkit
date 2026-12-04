using System;
using System.Net.Sockets;
using Jory.Communication.Logging;

namespace Jory.Communication.Sockets
{
    /// <summary>
    /// Socket 选项扩展：TCP 保活、Nagle 开关、缓冲区尺寸。
    /// KeepAliveValues 为 Windows 专用控制码，其他平台自动降级为仅开启 SO_KEEPALIVE。
    /// </summary>
    public static class SocketExtensions
    {
        /// <summary>本类日志器</summary>
        private static readonly ILogger _log = Log.For(typeof(SocketExtensions));

        /// <summary>
        /// 配置 TCP 保活。keepAliveTime 与 keepAliveInterval 仅在 Windows 生效。
        /// </summary>
        /// <param name="socket">目标 Socket</param>
        /// <param name="enable">是否启用保活</param>
        /// <param name="keepAliveTime">首次探测前的空闲时间（毫秒）</param>
        /// <param name="keepAliveInterval">探测间隔（毫秒）</param>
        /// <returns>保活开关设置成功为 true；平台不支持探测参数时仍返回 true，仅记录警告</returns>
        /// <exception cref="ArgumentNullException"><paramref name="socket"/> 为 null</exception>
        public static bool SetKeepAlive(this Socket socket, bool enable, int keepAliveTime, int keepAliveInterval)
        {
            if (socket == null) throw new ArgumentNullException(nameof(socket));

            try
            {
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, enable);
                if (!enable) return true;

                // 结构：[4]启用标志 | [4]空闲时间 | [4]探测间隔，均为小端 Int32
                byte[] values = new byte[12];
                BitConverter.GetBytes(1).CopyTo(values, 0);
                BitConverter.GetBytes(keepAliveTime).CopyTo(values, 4);
                BitConverter.GetBytes(keepAliveInterval).CopyTo(values, 8);

                try
                {
                    socket.IOControl(IOControlCode.KeepAliveValues, values, null);
                }
                catch (PlatformNotSupportedException)
                {
                    return true;
                }
                catch (SocketException ex)
                {
                    _log.Warn(ex, "设置保活时间失败（已启用 SO_KEEPALIVE）");
                    return true;
                }

                return true;
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "设置保活失败");
                return false;
            }
        }

        /// <summary>设置 Nagle 算法开关，返回是否设置成功</summary>
        /// <param name="socket">目标 Socket</param>
        /// <param name="noDelay">为 true 时禁用 Nagle，小包立即发送</param>
        /// <returns>设置成功为 true；Socket 已关闭等异常时返回 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="socket"/> 为 null</exception>
        public static bool SetNoDelay(this Socket socket, bool noDelay)
        {
            if (socket == null) throw new ArgumentNullException(nameof(socket));

            try
            {
                socket.NoDelay = noDelay;
                return true;
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "设置 NoDelay 失败");
                return false;
            }
        }

        /// <summary>设置收发缓冲区尺寸，传 0 表示保持系统默认</summary>
        /// <param name="socket">目标 Socket</param>
        /// <param name="receiveBufferSize">接收缓冲区字节数，小于等于 0 时不改动</param>
        /// <param name="sendBufferSize">发送缓冲区字节数，小于等于 0 时不改动</param>
        /// <returns>全部设置成功为 true；任一设置抛异常时为 false</returns>
        /// <exception cref="ArgumentNullException"><paramref name="socket"/> 为 null</exception>
        public static bool SetBufferSizes(this Socket socket, int receiveBufferSize, int sendBufferSize)
        {
            if (socket == null) throw new ArgumentNullException(nameof(socket));

            bool ok = true;
            try
            {
                if (receiveBufferSize > 0) socket.ReceiveBufferSize = receiveBufferSize;
                if (sendBufferSize > 0) socket.SendBufferSize = sendBufferSize;
            }
            catch (Exception ex)
            {
                _log.Warn(ex, "设置缓冲区尺寸失败");
                ok = false;
            }

            return ok;
        }
    }
}
