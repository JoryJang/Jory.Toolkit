using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace Jory.Common
{
    /// <summary>
    /// 判断绑定值与参数是否相等 -> bool（目标类型为 Visibility 时自动转为 Visible / Collapsed）。
    /// 优先按数值比较（例如 int 1 与 double 1.0 视为相等），失败时回退到引用/值相等。
    /// 常用于高亮选中项、Tab 选中态等。单向转换器（ConvertBack 返回 UnsetValue）。
    /// </summary>
    [ValueConversion(typeof(object), typeof(bool))]
    public class EqualityConverter : IValueConverter
    {
        /// <summary>
        /// 比较绑定源值与参数是否相等。
        /// </summary>
        /// <param name="value">绑定源值，可为任意类型。</param>
        /// <param name="targetType">目标类型。为 <see cref="Visibility"/> 时返回可视性，为 <see cref="bool"/> 时返回比较结果。</param>
        /// <param name="parameter">转换器参数，作为比较基准。</param>
        /// <param name="culture">区域信息，本转换器不使用。</param>
        /// <returns>目标类型为 Visibility 时，相等返回 <see cref="Visibility.Visible"/>，否则返回 <see cref="Visibility.Collapsed"/>；其余情况返回相等判定的 bool。</returns>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool equal = AreEqual(value, parameter);

            if (targetType == typeof(Visibility))
                return equal ? Visibility.Visible : Visibility.Collapsed;
            if (targetType == typeof(bool))
                return equal;

            return equal;
        }

        /// <summary>
        /// 反向转换，本转换器不支持写回。
        /// </summary>
        /// <param name="value">绑定目标回传值，不使用。</param>
        /// <param name="targetType">目标类型，不使用。</param>
        /// <param name="parameter">转换器参数，不使用。</param>
        /// <param name="culture">区域信息，不使用。</param>
        /// <returns>恒返回 <see cref="DependencyProperty.UnsetValue"/>，表示源属性保持原值。</returns>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return DependencyProperty.UnsetValue;
        }

        /// <summary>
        /// 按“数值优先、失败回退”的策略判定相等。
        /// </summary>
        /// <param name="value">左操作数，须实现 <see cref="IComparable"/> 才尝试数值比较。</param>
        /// <param name="parameter">右操作数，须实现 <see cref="IConvertible"/> 才尝试转换为 <paramref name="value"/> 的类型。</param>
        /// <returns>数值比较或 <see cref="object.Equals(object, object)"/> 判定为相等时返回 true。</returns>
        private static bool AreEqual(object value, object parameter)
        {
            if (value == null && parameter == null) return true;
            if (value == null || parameter == null) return false;

            if (value is IComparable && parameter is IConvertible)
            {
                try
                {
                    object converted = System.Convert.ChangeType(parameter, value.GetType(), CultureInfo.InvariantCulture);
                    return ((IComparable)value).CompareTo(converted) == 0;
                }
                catch
                {
                    // 回退到引用/值相等比较
                }
            }

            return object.Equals(value, parameter);
        }
    }
}
