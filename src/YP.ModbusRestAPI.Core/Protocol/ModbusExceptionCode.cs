namespace YP.ModbusRestAPI.Core.Protocol;

/// <summary>
/// Modbus 应用协议异常码（异常响应中功能码最高位置 1，后跟此码）。
/// </summary>
public enum ModbusExceptionCode : byte
{
    /// <summary>非法功能码。</summary>
    IllegalFunction = 0x01,

    /// <summary>非法数据地址。</summary>
    IllegalDataAddress = 0x02,

    /// <summary>非法数据值。</summary>
    IllegalDataValue = 0x03,

    /// <summary>从站设备故障。</summary>
    ServerFailure = 0x04,

    /// <summary>已确认（需较长时间处理）。</summary>
    Acknowledge = 0x05,

    /// <summary>从站设备忙。</summary>
    ServerBusy = 0x06,

    /// <summary>网关路径不可用。</summary>
    GatewayPathUnavailable = 0x0A,

    /// <summary>网关目标设备无响应。</summary>
    GatewayTargetNoResponse = 0x0B
}
