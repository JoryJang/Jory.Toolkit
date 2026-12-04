using System.ComponentModel;

namespace Jory.ToolkitDemo.Models
{
    /// <summary>TCP 字节流分包方式。UDP 由协议栈保证报文边界，不使用该设置。</summary>
    public enum ProtocolMode
    {
        [Description("原始流（不分包）")]
        Raw = 0,

        [Description("文本行（0x0A 分隔）")]
        Line = 1,

        [Description("长度前缀（4 字节大端）")]
        LengthPrefix = 2
    }
}
