namespace YP.ModbusRestAPI.Core.DataTypes;

/// <summary>
/// 点位数据类型。常见 PLC 寄存器组合均可表达。
/// </summary>
public enum DataType
{
    /// <summary>布尔位。可来自线圈/离散输入，也可来自寄存器的指定位。</summary>
    Bool,

    /// <summary>16 位有符号整数，占 1 个寄存器。</summary>
    Int16,

    /// <summary>16 位无符号整数，占 1 个寄存器。</summary>
    UInt16,

    /// <summary>32 位有符号整数，占 2 个寄存器。</summary>
    Int32,

    /// <summary>32 位无符号整数，占 2 个寄存器。</summary>
    UInt32,

    /// <summary>64 位有符号整数，占 4 个寄存器。</summary>
    Int64,

    /// <summary>64 位无符号整数，占 4 个寄存器。</summary>
    UInt64,

    /// <summary>32 位 IEEE 754 浮点数，占 2 个寄存器。</summary>
    Float32,

    /// <summary>64 位 IEEE 754 浮点数，占 4 个寄存器。</summary>
    Float64,

    /// <summary>ASCII 字符串，寄存器数量由点位 RegisterCount 指定。</summary>
    String
}
