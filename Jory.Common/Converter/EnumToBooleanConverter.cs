using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Jory.Common
{
    /// <summary>
    /// 枚举 &lt;-&gt; bool 转换器，常用于 RadioButton 与枚举属性双向绑定。
    /// 用法：将 ConverterParameter 设为枚举成员名（或基础值）。
    ///   Convert     ：绑定值等于参数时返回 true，否则 false。
    ///   ConvertBack ：当 bool 为 true 时返回参数对应的枚举值；为 false 时返回 UnsetValue。
    /// </summary>
    [ValueConversion(typeof(Enum), typeof(bool))]
    public class EnumToBooleanConverter : IValueConverter
    {
        /// <summary>
        /// 比较枚举值与参数是否一致。
        /// </summary>
        /// <param name="value">绑定源值，通常为枚举成员，按 <see cref="object.ToString"/> 结果参与比较。</param>
        /// <param name="targetType">目标类型，本方向不使用。</param>
        /// <param name="parameter">转换器参数，通常为枚举成员名。可为 <see cref="Enum"/>、字符串或基础值。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>值与参数按字符串忽略大小写相等时返回 true；任一为 null 时返回 false。</returns>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null)
                return false;

            return string.Equals(value.ToString(), parameter.ToString(), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 由 bool 还原枚举值，供 RadioButton 选中时回写源属性。
        /// </summary>
        /// <param name="value">绑定目标回传值，仅 <c>true</c> 时产生枚举值。</param>
        /// <param name="targetType">目标类型，须为枚举类型；非枚举时解析失败并返回 UnsetValue。</param>
        /// <param name="parameter">转换器参数，作为枚举成员名参与解析（忽略大小写）。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>解析成功时返回对应枚举值；<paramref name="value"/> 非 true、参数为空或解析失败时返回 <see cref="DependencyProperty.UnsetValue"/>。</returns>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool && (bool)value && parameter != null)
            {
                try
                {
                    return Enum.Parse(targetType, parameter.ToString(), true);
                }
                catch
                {
                    return DependencyProperty.UnsetValue;
                }
            }

            return DependencyProperty.UnsetValue;
        }
    }
}
