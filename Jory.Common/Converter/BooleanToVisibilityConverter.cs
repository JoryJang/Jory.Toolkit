using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Jory.Common
{
    /// <summary>
    /// bool -> Visibility 转换器。
    /// 参数（不区分大小写，可组合，以逗号分隔）：
    ///   "Hidden"             ：不可见时使用 Visibility.Hidden 而非默认的 Collapsed。
    ///   "Inverse"/"!"/"Not"  ：反转结果（true -> 折叠，false -> 可见）。
    /// ConvertBack 支持从 Visibility 还原为 bool（同样遵循参数）。
    /// </summary>
    [ValueConversion(typeof(bool), typeof(Visibility))]
    public class BooleanToVisibilityConverter : IValueConverter
    {
        /// <summary>
        /// 把 bool 转换为 Visibility 或 bool。
        /// </summary>
        /// <param name="value">绑定源值。仅 <see cref="bool"/> 参与判断，其它类型（含 null）按 false 处理。</param>
        /// <param name="targetType">目标类型。为 <see cref="Visibility"/> 时返回可视性，为 <see cref="bool"/> 时返回可见标志；其它类型一律返回 Visibility。</param>
        /// <param name="parameter">转换参数，可含 "Hidden"（折叠态用 Hidden 代替 Collapsed）与 "Inverse"/"!"/"Not"（结果取反）。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>目标类型为 bool 时返回可见标志，否则返回 Visible / Hidden / Collapsed 之一。</returns>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool visible = value is bool && (bool)value;
            if (HasFlag(parameter, "inverse", "!", "not"))
                visible = !visible;

            Visibility collapsed = HasFlag(parameter, "hidden") ? Visibility.Hidden : Visibility.Collapsed;
            Visibility result = visible ? Visibility.Visible : collapsed;

            if (targetType == typeof(Visibility)) return result;
            if (targetType == typeof(bool)) return visible;
            return result;
        }

        /// <summary>
        /// 把 Visibility 还原为 bool 或 Visibility。
        /// 仅当 <paramref name="value"/> 为 <see cref="Visibility.Visible"/> 时视为可见，
        /// 其它输入（含 bool 类型的 true）一律视为不可见，因此该方向不是 <see cref="Convert"/> 的严格逆运算。
        /// </summary>
        /// <param name="value">绑定目标回传值，通常为 <see cref="Visibility"/>。</param>
        /// <param name="targetType">目标类型。为 <see cref="bool"/> 时返回可见标志，否则返回 Visibility。</param>
        /// <param name="parameter">转换参数，支持 "Inverse"/"!"/"Not" 取反；"Hidden" 在此方向无意义。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>目标类型为 bool 时返回可见标志，否则返回 Visible 或 Collapsed（此方向不产生 Hidden）。</returns>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool visible = value is Visibility && (Visibility)value == Visibility.Visible;
            if (HasFlag(parameter, "inverse", "!", "not"))
                visible = !visible;

            if (targetType == typeof(bool)) return visible;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>
        /// 判断参数字符串是否包含任一关键字（子串匹配、忽略大小写）。
        /// </summary>
        /// <param name="parameter">转换器参数，非字符串或空串时返回 false。</param>
        /// <param name="keywords">待匹配的关键字集合，命中任意一个即返回 true。</param>
        /// <returns>命中任一关键字返回 true，否则返回 false。</returns>
        internal static bool HasFlag(object parameter, params string[] keywords)
        {
            string p = parameter as string;
            if (string.IsNullOrEmpty(p)) return false;
            p = p.ToLowerInvariant();
            foreach (string k in keywords)
            {
                if (p.IndexOf(k, StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }
    }
}
