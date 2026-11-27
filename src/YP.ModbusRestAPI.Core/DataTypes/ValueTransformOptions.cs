namespace YP.ModbusRestAPI.Core.DataTypes;

/// <summary>
/// 高低位转换管线。所有开关默认关闭，按需叠加；读/写双向互逆。
/// 应用顺序（读）：字节序重排 → 半字节交换 → 位反转 → 提取 → 类型解析 → BCD/格雷码 → 取反 → 缩放偏移。
/// 写操作按完全相反的顺序还原。
/// </summary>
public sealed class ValueTransformOptions
{
    /// <summary>位反转：每个 16 位字内 bit 顺序颠倒（bit0↔bit15），双向自反。</summary>
    public bool BitReverse { get; set; }

    /// <summary>半字节交换：每个字节内高 4 位与低 4 位互换，双向自反。</summary>
    public bool NibbleSwap { get; set; }

    /// <summary>8421 BCD 码与二进制互转，仅对整数类型有效。</summary>
    public bool Bcd { get; set; }

    /// <summary>格雷码与二进制互转，仅对整数类型有效。</summary>
    public bool Gray { get; set; }

    /// <summary>字节提取：-1 不启用，0 取重排后首寄存器的高字节，1 取低字节。</summary>
    public int ByteIndex { get; set; } = -1;

    /// <summary>位域提取起始位（0 基，bit0 为最低位），-1 不启用。</summary>
    public int BitFieldStart { get; set; } = -1;

    /// <summary>位域长度，1~16，配合 <see cref="BitFieldStart"/> 使用。</summary>
    public int BitFieldLength { get; set; } = 1;

    /// <summary>布尔取反，用于常开/常闭信号适配。</summary>
    public bool Invert { get; set; }

    /// <summary>加性偏移：最终值 = 原始值 × Scale + Offset。</summary>
    public double Offset { get; set; }

    /// <summary>是否存在需要从原寄存器读-改-写的提取类配置。</summary>
    public bool HasExtraction => ByteIndex >= 0 || BitFieldStart >= 0;
}
