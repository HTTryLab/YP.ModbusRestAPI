namespace YP.ModbusRestAPI.Core.DataTypes;

/// <summary>
/// 多寄存器数据的字节序/字序。以 32 位值 0x12345678 的四个字节 A=12 B=34 C=56 D=78 表示：
/// <list type="bullet">
///   <item>ABCD：高字在前、字内高字节在前（Modbus 标准大端）。</item>
///   <item>CDAB：高字在前、字内低字节在前（字内小端）。</item>
///   <item>BADC：低字在前、字内高字节在前（字序交换）。</item>
///   <item>DCBA：低字在前、字内低字节在前（完全反转）。</item>
/// </list>
/// </summary>
public enum ByteOrder
{
    ABCD,
    CDAB,
    BADC,
    DCBA
}
