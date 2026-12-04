using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace Jory.Common
{
    /// <summary>
    /// 进程转储辅助类，封装 dbghelp.dll 的 MiniDumpWriteDump，用于把当前进程的内存状态写入 .dmp 文件。
    /// 典型用途：在未处理异常中落盘转储，供后续离线分析。
    /// </summary>
    public static class DumpHelper
    {
        /// <summary>
        /// 转储类型标志位，取值与含义对应 dbghelp.h 中的 MINIDUMP_TYPE。
        /// 可按位组合使用（例如 MiniDumpWithFullMemory | MiniDumpWithHandleData）。
        /// </summary>
        [Flags]
        public enum DumpType : uint
        {
            /// <summary>最小转储：仅线程栈、模块列表与少量元数据。</summary>
            MiniDumpNormal = 0x00000000,

            /// <summary>包含已加载模块的数据段，可读取全局变量与静态变量。</summary>
            MiniDumpWithDataSegs = 0x00000001,
            /// <summary>包含进程全部可读内存，信息最完整，文件体积最大。</summary>
            MiniDumpWithFullMemory = 0x00000002,
            /// <summary>包含句柄表信息，可用于排查句柄泄漏。</summary>
            MiniDumpWithHandleData = 0x00000004,
            /// <summary>过滤栈内存，仅保留被扫描命中的部分，减小体积。</summary>
            MiniDumpFilterMemory = 0x00000008,
            /// <summary>扫描栈内存以识别指向堆对象的引用，供后续分析工具还原可达对象。</summary>
            MiniDumpScanMemory = 0x00000010,
            /// <summary>包含已卸载模块的列表及其信息，便于定位残留栈帧所属模块。</summary>
            MiniDumpWithUnloadedModules = 0x00000020,
            /// <summary>包含仅被栈间接引用的内存页。</summary>
            MiniDumpWithIndirectlyReferencedMemory = 0x00000040,
            /// <summary>模块路径仅记录文件名，剔除本机目录结构。</summary>
            MiniDumpFilterModulePaths = 0x00000080,
            /// <summary>包含进程与线程的完整执行状态数据（TEB、线程上下文等）。</summary>
            MiniDumpWithProcessThreadData = 0x00000100,
            /// <summary>包含全部私有可读写内存页。</summary>
            MiniDumpWithPrivateReadWriteMemory = 0x00000200,
            /// <summary>不包含可选数据（如部分线程与模块附加信息），减小体积。</summary>
            MiniDumpWithoutOptionalData = 0x00000400,
            /// <summary>包含完整的内存区域信息（VirtualQuery 结果）。</summary>
            MiniDumpWithFullMemoryInfo = 0x00000800,
            /// <summary>包含线程的创建时间、优先级、亲和性等扩展信息。</summary>
            MiniDumpWithThreadInfo = 0x00001000,
            /// <summary>包含代码段内容，无需原始二进制即可反汇编。</summary>
            MiniDumpWithCodeSegs = 0x00002000,
            /// <summary>不包含辅助状态数据（如应用私有转储流）。</summary>
            MiniDumpWithoutAuxiliaryState = 0x00004000,
            /// <summary>包含完整的辅助状态数据。</summary>
            MiniDumpWithFullAuxiliaryState = 0x00008000,
            /// <summary>包含私有写时复制内存页。</summary>
            MiniDumpWithPrivateWriteCopyMemory = 0x00010000,
            /// <summary>忽略无法读取的内存区域，避免转储因访问失败而中断。</summary>
            MiniDumpIgnoreInaccessibleMemory = 0x00020000,
            /// <summary>有效标志位掩码，用于校验 MINIDUMP_TYPE 取值，本身不是转储选项。</summary>
            MiniDumpValidTypeFlags = 0x0003ffff,
        };

        //typedef struct _MINIDUMP_EXCEPTION_INFORMATION {
        //    DWORD ThreadId;
        //    PEXCEPTION_POINTERS ExceptionPointers;
        //    BOOL ClientPointers;
        //} MINIDUMP_EXCEPTION_INFORMATION, *PMINIDUMP_EXCEPTION_INFORMATION;
        /// <summary>
        /// MINIDUMP_EXCEPTION_INFORMATION 的托管映射，作为 MiniDumpWriteDump 的异常信息参数。
        /// 字段顺序与 Pack=4 必须与 dbghelp.h 保持一致，否则 64 位下布局错位。
        /// </summary>
        [StructLayout(LayoutKind.Sequential, Pack = 4)]  // Pack=4 is important! So it works also for x64!
        private struct MiniDumpExceptionInformation
        {
            /// <summary>触发转储的线程 ID。</summary>
            public uint ThreadId;
            /// <summary>指向 EXCEPTION_POINTERS 的非托管指针，通常取自 Marshal.GetExceptionPointers()。</summary>
            public IntPtr ExceptioonPointers;

            /// <summary>指针是否属于客户端地址空间；本类固定传 false，由 dbghelp 按服务端视角解析。</summary>
            [MarshalAs(UnmanagedType.Bool)]
            public bool ClientPointers;
        }

        //BOOL
        //WINAPI
        //MiniDumpWriteDump(
        //    __in HANDLE hProcess,
        //    __in DWORD ProcessId,
        //    __in HANDLE hFile,
        //    __in MINIDUMP_TYPE DumpType,
        //    __in_opt PMINIDUMP_EXCEPTION_INFORMATION ExceptionParam,
        //    __in_opt PMINIDUMP_USER_STREAM_INFORMATION UserStreamParam,
        //    __in_opt PMINIDUMP_CALLBACK_INFORMATION CallbackParam
        //    );
        [DllImport("dbghelp.dll", EntryPoint = "MiniDumpWriteDump", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        private static extern bool MiniDumpWriteDump(IntPtr hProcess, uint processId, IntPtr hFile, uint dumpType, ref MiniDumpExceptionInformation expParam, IntPtr userStreamParam, IntPtr callbackParam);

        [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId", ExactSpelling = true)]
        private static extern uint GetCurrentThreadId();

        [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcess", ExactSpelling = true)]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcessId", ExactSpelling = true)]
        private static extern uint GetCurrentProcessId();

        /// <summary>
        /// 把当前进程转储到 <c>当前工作目录\Dump\yyyy-MM-dd HH-mm-ss.dmp</c>，使用完整内存模式。
        /// </summary>
        /// <returns>MiniDumpWriteDump 执行成功返回 true；写入失败或抛出异常返回 false。</returns>
        public static bool Write()
        {
            string dumpFile = Path.Combine(Environment.CurrentDirectory, "Dump", string.Format("{0}.dmp", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss")));
            return Write(dumpFile);
        }

        /// <summary>
        /// 把当前进程转储到指定文件，使用 <see cref="DumpType.MiniDumpWithFullMemory"/> 模式。
        /// </summary>
        /// <param name="fileName">转储文件的完整路径；所在目录不存在时会自动创建。</param>
        /// <returns>写入成功返回 true；失败返回 false（异常被内部吞掉，不向调用方抛出）。</returns>
        public static bool Write(string fileName)
        {
            return Write(fileName, DumpType.MiniDumpWithFullMemory);
        }

        /// <summary>
        /// 把当前进程按指定模式转储到指定文件。
        /// 写入前会清理同目录下超过 7 天的旧 .dmp 文件。
        /// </summary>
        /// <param name="fileName">转储文件的完整路径；须为绝对路径，否则 <see cref="Path.GetDirectoryName"/> 可能返回空。</param>
        /// <param name="dumpType">转储类型，可按位组合以平衡信息量与文件体积。</param>
        /// <returns>MiniDumpWriteDump 的返回值转换为 bool；任何异常（IO、权限、旧文件清理失败）均返回 false。</returns>
        public static bool Write(string fileName, DumpType dumpType)
        {
            try
            {
                var path = Path.GetDirectoryName(fileName);
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
                ClearOldFile(path);
                using (var fs = new FileStream(fileName, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    MiniDumpExceptionInformation exp;
                    exp.ThreadId = GetCurrentThreadId();
                    exp.ClientPointers = false;
                    exp.ExceptioonPointers = Marshal.GetExceptionPointers();
                    var ret = MiniDumpWriteDump(GetCurrentProcess(), GetCurrentProcessId(), fs.SafeFileHandle.DangerousGetHandle(), (uint)dumpType, ref exp, IntPtr.Zero, IntPtr.Zero);
                    return ret;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 删除指定目录下创建时间超过 <paramref name="saveTimeout"/> 天的 .dmp 文件。
        /// 文件名须符合 <c>yyyy-MM-dd HH-mm-ss.dmp</c>，否则解析异常会向上抛出并由调用方捕获。
        /// </summary>
        /// <param name="path">待清理的目录，仅扫描该目录本身，不含子目录。</param>
        /// <param name="saveTimeout">保留天数，按 TimeSpan.Days 比较，因此实际保留 (saveTimeout, saveTimeout+1] 天区间内的文件。</param>
        private static void ClearOldFile(string path, int saveTimeout = 7)
        {
            var files = Directory.GetFiles(path, "*.dmp", SearchOption.TopDirectoryOnly);
            if (files.Length == 0)
            {
                return;
            }
            var currentTime = DateTime.Now;
            foreach (var item in files)
            {
                var timeStr = Path.GetFileName(item).Split('.')[0];
                var cultureInfo = CultureInfo.CreateSpecificCulture("zh-CN");
                var format = "yyyy-MM-dd HH-mm-ss";
                var createTime = DateTime.ParseExact(timeStr, format, cultureInfo);
                TimeSpan span = currentTime - createTime;
                if (span.Days > saveTimeout)
                {
                    File.Delete(item);
                }
            }
        }
    }
}
