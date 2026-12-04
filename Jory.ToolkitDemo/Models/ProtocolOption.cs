namespace Jory.ToolkitDemo.Models
{
    /// <summary>协议下拉项：把枚举包装成可直接显示的对象。</summary>
    public sealed class ProtocolOption
    {
        public ProtocolOption(ProtocolMode mode, string text)
        {
            Mode = mode;
            Text = text;
        }

        public ProtocolMode Mode { get; }

        public string Text { get; }

        public override string ToString()
        {
            return Text;
        }
    }
}
