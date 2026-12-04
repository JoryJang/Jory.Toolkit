using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Jory.Common
{
    /// <summary>
    /// 多值 bool 组合转换器（IMultiValueConverter），用于 MultiBinding。
    /// 参数（不区分大小写）：
    ///   "Any" ：任意一个为 true 即 true（默认 "All"：全部为 true 才为 true）。
    /// 目标类型为 Visibility 时，true -> Visible，false -> Collapsed。
    /// ConvertBack 不支持（返回 null）。
    /// </summary>
    [ValueConversion(typeof(object[]), typeof(bool))]
    public class MultiBooleanConverter : IMultiValueConverter
    {
        /// <summary>
        /// 按 "Any"/"All" 语义组合多个绑定值。
        /// </summary>
        /// <param name="values">多绑定源值集合。非 bool 元素在 All 模式下视为 false，在 Any 模式下视为 false 且不参与短路。为 null 时 All 返回 true、Any 返回 false。</param>
        /// <param name="targetType">目标类型。为 <see cref="Visibility"/> 时返回可视性，否则返回组合后的 bool。</param>
        /// <param name="parameter">转换器参数，包含 "Any" 时按“任一为真”组合，否则按“全部为真”组合。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>目标类型为 Visibility 时返回 Visible / Collapsed，否则返回组合结果。</returns>
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            bool any = BooleanToVisibilityConverter.HasFlag(parameter, "any");
            bool result;

            if (any)
            {
                result = false;
                if (values != null)
                {
                    foreach (object v in values)
                    {
                        if (v is bool && (bool)v)
                        {
                            result = true;
                            break;
                        }
                    }
                }
            }
            else
            {
                result = true;
                if (values != null)
                {
                    foreach (object v in values)
                    {
                        if (!(v is bool && (bool)v))
                        {
                            result = false;
                            break;
                        }
                    }
                }
            }

            if (targetType == typeof(Visibility))
                return result ? Visibility.Visible : Visibility.Collapsed;

            return result;
        }

        /// <summary>
        /// 反向转换，多值写回无法确定拆分规则，故不支持。
        /// </summary>
        /// <param name="value">绑定目标回传值，不使用。</param>
        /// <param name="targetTypes">各绑定源的目标类型集合，不使用。</param>
        /// <param name="parameter">转换器参数，不使用。</param>
        /// <param name="culture">区域信息，不使用。</param>
        /// <returns>恒返回 null，多绑定源保持原值。</returns>
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            return null;
        }
    }
}
