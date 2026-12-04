using System;

namespace Jory.ToolkitDemo.Models
{
    /// <summary>
    /// 枚举下拉项：把 System.IO.Ports 等外部枚举包装成带中文文案的对象，
    /// 供 ComboBox 以 DisplayMemberPath="Text" 绑定（与 <see cref="ProtocolOption"/> 同思路）。
    /// </summary>
    /// <typeparam name="T">枚举类型</typeparam>
    public sealed class EnumOption<T> where T : struct
    {
        public EnumOption(T value, string text)
        {
            Value = value;
            Text = text ?? value.ToString();
        }

        /// <summary>实际枚举值</summary>
        public T Value { get; }

        /// <summary>界面显示文案</summary>
        public string Text { get; }

        public override string ToString()
        {
            return Text;
        }
    }
}
