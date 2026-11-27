using YP.ModbusRestAPI.Core.Protocol;

namespace YP.ModbusRestAPI.Core.Configuration;

/// <summary>
/// Modbus 根节点配置，对应 appsettings.json 中的 "Modbus" 节点。
/// </summary>
public class ModbusOptions
{
    public const string SectionName = "Modbus";

    /// <summary>设备列表。每个设备按 Name 唯一标识，REST 路由中使用该名称。</summary>
    public List<DeviceOptions> Devices { get; set; } = new();
}

/// <summary>
/// 单个 Modbus TCP 从站设备配置。
/// </summary>
public class DeviceOptions
{
    /// <summary>设备名称，用于 REST 路径和日志，须唯一。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>设备 IP 或主机名。</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>MODBUS TCP 端口，默认 502。</summary>
    public int Port { get; set; } = 502;

    /// <summary>从站单元 ID（Unit Identifier）。</summary>
    public byte UnitId { get; set; } = 1;

    /// <summary>单次通信超时（毫秒）。</summary>
    public int TimeoutMs { get; set; } = 3000;

    /// <summary>通信失败重试次数。</summary>
    public int Retries { get; set; } = 2;

    /// <summary>重试间隔（毫秒）。</summary>
    public int RetryDelayMs { get; set; } = 100;

    /// <summary>
    /// 请求在该设备的等待队列中最长停留时间（毫秒）。超过后立即返回"设备忙"，避免高并发下无限堆积。
    /// 0 表示不限制，一直等待。
    /// </summary>
    public int QueueTimeoutMs { get; set; } = 5000;

    /// <summary>是否启用该设备。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>该设备下的点位定义。</summary>
    public List<PointOptions> Points { get; set; } = new();
}

/// <summary>
/// 点位定义：把一个 Modbus 地址映射为带业务语义和数据类型的数据点。
/// </summary>
public class PointOptions
{
    /// <summary>点位名称，在设备内唯一，用于 REST 路径。</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>点位描述。</summary>
    public string? Description { get; set; }

    /// <summary>读取时使用的功能码。写入时根据数据类型自动选择对应写功能码。</summary>
    public ModbusFunctionCode FunctionCode { get; set; } = ModbusFunctionCode.ReadHoldingRegisters;

    /// <summary>起始地址（0 基）。例如 40001 对应地址 0，40002 对应地址 1。</summary>
    public ushort Address { get; set; }

    /// <summary>数据类型，决定寄存器数量与解析方式。</summary>
    public DataTypes.DataType DataType { get; set; } = DataTypes.DataType.UInt16;

    /// <summary>
    /// 字节序/字序。ABCD=标准大端（默认），CDAB=字内小端，BADC=字序交换，DCBA=完全反转。
    /// </summary>
    public DataTypes.ByteOrder ByteOrder { get; set; } = DataTypes.ByteOrder.ABCD;

    /// <summary>
    /// 占用的寄存器数量。0 表示按 DataType 自动推断；String 类型必须显式指定。
    /// </summary>
    public int RegisterCount { get; set; }

    /// <summary>
    /// 高低字交换开关（寄存器顺序反转）。以异或方式叠加到 ByteOrder 的字序上：
    /// ByteOrder=CDAB 且此值为 true 时，等价于 DCBA；ABCD + true 等价于 BADC。
    /// 对单寄存器类型（Bool/Int16/UInt16）无影响。
    /// </summary>
    public bool SwapHighLow { get; set; }

    /// <summary>
    /// 高低位转换管线：位反转、半字节交换、BCD/格雷码、字节与位域提取、布尔取反、加性偏移。
    /// 各开关默认关闭，读写双向互逆；详见 <see cref="DataTypes.ValueTransformOptions"/>。
    /// </summary>
    public DataTypes.ValueTransformOptions? Transform { get; set; }

    /// <summary>
    /// Bool 类型从寄存器取位时的位索引（0~15 为第 1 个寄存器，16~31 为第 2 个）。
    /// 线圈/离散输入类点位忽略此值。
    /// </summary>
    public int BitIndex { get; set; }

    /// <summary>读数缩放系数，最终值 = 原始值 × Scale。</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>小数位数，-1 表示不处理。</summary>
    public int Decimals { get; set; } = -1;

    /// <summary>工程单位，如 ℃、kPa、rpm，仅用于展示。</summary>
    public string? Unit { get; set; }

    /// <summary>是否允许写入。</summary>
    public bool Writable { get; set; } = true;
}
