using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Jory.Common
{
    /// <summary>
    /// 字符串为空（null / 空 / 仅空白） -> Collapsed（或 Hidden），否则 -> Visible。
    /// 参数（不区分大小写，可组合，以逗号分隔）：
    ///   "Inverse"/"!"/"Not" ：反转（空串 -> Visible）。
    ///   "Hidden"            ：不可见时使用 Visibility.Hidden。
    /// 单向转换器（ConvertBack 返回 UnsetValue）。
    /// </summary>
    [ValueConversion(typeof(string), typeof(Visibility))]
    public class StringNullOrEmptyToVisibilityConverter : IValueConverter
    {
        /// <summary>
        /// 依据绑定字符串是否为空或仅空白决定可视性。
        /// </summary>
        /// <param name="value">绑定源值，按字符串处理；非字符串或 null 视为空。</param>
        /// <param name="targetType">目标类型，本方向恒返回 <see cref="Visibility"/>，该参数不使用。</param>
        /// <param name="parameter">转换参数，可含 "Inverse"/"!"/"Not"（反转判定）与 "Hidden"（折叠态用 Hidden 代替 Collapsed）。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>字符串非空且非纯空白返回 Visible，否则返回 Collapsed 或 Hidden（取决于参数与反转标志）。</returns>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool empty = string.IsNullOrWhiteSpace(value as string);
            bool visible = BooleanToVisibilityConverter.HasFlag(parameter, "inverse", "!", "not")
                ? empty
                : !empty;

            Visibility collapsed = BooleanToVisibilityConverter.HasFlag(parameter, "hidden")
                ? Visibility.Hidden
                : Visibility.Collapsed;

            return visible ? Visibility.Visible : collapsed;
        }

        /// <summary>
        /// 反向转换，由空串判定推导出的写回值无意义，故不支持。
        /// </summary>
        /// <param name="value">绑定目标回传值，不使用。</param>
        /// <param name="targetType">目标类型，不使用。</param>
        /// <param name="parameter">转换器参数，不使用。</param>
        /// <param name="culture">区域信息，不使用。</param>
        /// <returns>恒返回 <see cref="DependencyProperty.UnsetValue"/>，源属性保持原值。</returns>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }
    }
}
