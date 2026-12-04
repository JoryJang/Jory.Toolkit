using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Jory.Common
{
    /// <summary>
    /// 耗时测量辅助类，基于 <see cref="System.Diagnostics.Stopwatch"/>。
    /// </summary>
    public class StopwatchHelper
    {
        /// <summary>
        /// 同步执行委托并返回其耗时（毫秒，整数）。
        /// </summary>
        /// <param name="action">待测量的委托，不允许为 null；其内部异常会直接向调用方抛出。</param>
        /// <returns>委托执行所消耗的毫秒数，精度为 1 毫秒，低于 1 毫秒的操作返回 0。</returns>
        public static long Execute(Action action)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            action();
            return sw.ElapsedMilliseconds;
        }

        /// <summary>
        /// 同步执行委托并返回其耗时（毫秒，含小数）。
        /// </summary>
        /// <param name="action">待测量的委托，不允许为 null；其内部异常会向调用方抛出，但不影响计时结束。</param>
        /// <returns>委托执行所消耗的毫秒数（double），保留小数部分，适用于亚毫秒级操作。</returns>
        public static double Measure(Action action)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                action();
            }
            finally
            {
                sw.Stop(); // 无论业务代码是否报错，都确保秒表停下来
            }
            return sw.Elapsed.TotalMilliseconds; // 返回 double，保留小数，避免极快操作显示 0ms
        }
    }
}
