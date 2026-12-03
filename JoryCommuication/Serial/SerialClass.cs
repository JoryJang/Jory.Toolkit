using System;
using System.IO.Ports;
using System.Diagnostics;

namespace Jory.Communication.Serial
{
    /// <summary>
    /// 串口通信管理类，封装串口的打开、关闭、数据收发功能
    /// 提供事件通知机制处理接收数据
    /// </summary>
    public class SerialClass
    {
        #region 字段定义

        /// <summary>
        /// 数据接收事件委托
        /// 当串口接收到数据时触发，参数为接收到的字节数组
        /// </summary>
        public Action<byte[]> DataReceived;

        /// <summary>
        /// 底层串口操作对象
        /// </summary>
        public SerialPort m_SerialPort;

        #endregion

        #region 构造函数

        /// <summary>
        /// 初始化SerialClass实例，创建内部SerialPort对象
        /// </summary>
        public SerialClass()
        {
            m_SerialPort = new SerialPort();
        }

        #endregion

        #region 公共方法

        /// <summary>
        /// 初始化并打开串口
        /// </summary>
        /// <param name="comNum">串口号（数字部分，如COM3传入3）</param>
        /// <param name="comBaud">波特率（如9600、115200等）</param>
        /// <returns>打开成功返回true，失败返回false</returns>
        public bool OpenSerialPort(int comNum, int comBaud)
        {
            // 若串口已打开，先关闭
            if (m_SerialPort.IsOpen)
            {
                m_SerialPort.Close();
            }

            // 调用内部打开方法
            return OpenCom(comNum, comBaud);
        }

        /// <summary>
        /// 关闭串口连接
        /// </summary>
        public void CloseSerialPort()
        {
            CloseCom();
        }

        /// <summary>
        /// 向串口写入字节数据
        /// </summary>
        /// <param name="data">要发送的字节数组</param>
        /// <returns>发送成功返回true，失败返回false</returns>
        public bool WriteToCom(byte[] data)
        {
            // 验证串口状态
            if (!m_SerialPort.IsOpen)
            {
                return false;
            }

            try
            {
                // 写入数据（从偏移0开始，发送全部长度）
                m_SerialPort.Write(data, 0, data.Length);
                return true;
            }
            catch (Exception ex)
            {
                // 记录错误日志
                Trace.TraceError(
                    "写串口异常.数据:{0}，异常原因：{1}",
                    BitConverter.ToString(data),
                    ex.Message
                );
                return false;
            }
        }

        /// <summary>
        /// 向串口写入字符串数据
        /// </summary>
        /// <param name="data">要发送的字符串</param>
        /// <returns>发送成功返回true，失败返回false</returns>
        public bool WriteToCom(string data)
        {
            // 验证串口状态
            if (!m_SerialPort.IsOpen)
            {
                return false;
            }

            try
            {
                // 直接写入字符串（使用SerialPort默认编码）
                m_SerialPort.Write(data);
                return true;
            }
            catch (Exception ex)
            {
                // 记录错误日志
                Trace.TraceError(
                    "写串口异常.数据:{0}，异常原因：{1}",
                    data,
                    ex.Message
                );
                return false;
            }
        }

        #endregion

        #region 私有方法

        /// <summary>
        /// 内部打开串口实现
        /// </summary>
        /// <param name="comNum">串口号（数字）</param>
        /// <param name="comBaud">波特率</param>
        /// <returns>打开成功返回true</returns>
        private bool OpenCom(int comNum, int comBaud)
        {
            try
            {
                // 若已打开则直接返回成功
                if (m_SerialPort.IsOpen)
                {
                    return true;
                }

                // 配置串口参数
                m_SerialPort.PortName = string.Format("COM{0}", comNum); // 端口名（如COM3）
                m_SerialPort.BaudRate = comBaud;                        // 波特率
                m_SerialPort.Parity = Parity.None;                       // 校验位：无
                m_SerialPort.DataBits = 8;                               // 数据位：8
                m_SerialPort.WriteBufferSize = 1024;                     // 写缓冲区大小
                m_SerialPort.ReadBufferSize = 1024;                      // 读缓冲区大小
                m_SerialPort.WriteTimeout = 3000;                        // 写超时：3秒
                m_SerialPort.ReadTimeout = 3000;                         // 读超时：3秒

                // 打开串口并注册数据接收事件
                m_SerialPort.Open();
                m_SerialPort.DataReceived += SerialPort_DataReceived;

                return true;
            }
            catch (Exception ex)
            {
                // 记录错误日志
                Trace.TraceError(ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 内部关闭串口实现
        /// </summary>
        private void CloseCom()
        {
            try
            {
                if (m_SerialPort.IsOpen)
                {
                    // 解除事件订阅，避免内存泄漏
                    m_SerialPort.DataReceived -= SerialPort_DataReceived;
                    m_SerialPort.Close();
                }
            }
            catch (Exception ex)
            {
                // 记录错误日志
                Trace.TraceError(ex.ToString());
            }
        }

        /// <summary>
        /// 串口数据接收事件处理函数
        /// </summary>
        private void SerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            try
            {
                // 验证串口状态
                if (!m_SerialPort.IsOpen)
                {
                    return;
                }

                // 获取接收缓冲区中的字节数
                int byteLenth = m_SerialPort.BytesToRead;
                if (byteLenth <= 0)
                {
                    return;
                }

                // 读取数据到缓冲区
                byte[] buffer = new byte[byteLenth];
                int actualRead = m_SerialPort.Read(buffer, 0, byteLenth);

                // 触发数据接收事件（仅当有订阅者时）
                if (DataReceived != null && actualRead > 0)
                {
                    DataReceived.Invoke(buffer);
                }
            }
            catch (Exception ex)
            {
                // 记录错误日志
                Trace.TraceError(ex.Message);
            }
        }

        #endregion
    }
}