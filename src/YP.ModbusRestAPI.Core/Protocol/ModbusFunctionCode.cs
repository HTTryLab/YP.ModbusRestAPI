namespace YP.ModbusRestAPI.Core.Protocol;

/// <summary>
/// 支持的 Modbus 功能码。
/// </summary>
public enum ModbusFunctionCode : byte
{
    /// <summary>读线圈（可读写位），功能码 0x01。</summary>
    ReadCoils = 0x01,

    /// <summary>读离散输入（只读位），功能码 0x02。</summary>
    ReadDiscreteInputs = 0x02,

    /// <summary>读保持寄存器（可读写 16 位字），功能码 0x03。</summary>
    ReadHoldingRegisters = 0x03,

    /// <summary>读输入寄存器（只读 16 位字），功能码 0x04。</summary>
    ReadInputRegisters = 0x04,

    /// <summary>写单个线圈，功能码 0x05。</summary>
    WriteSingleCoil = 0x05,

    /// <summary>写单个保持寄存器，功能码 0x06。</summary>
    WriteSingleRegister = 0x06,

    /// <summary>写多个线圈，功能码 0x0F。</summary>
    WriteMultipleCoils = 0x0F,

    /// <summary>写多个保持寄存器，功能码 0x10。</summary>
    WriteMultipleRegisters = 0x10
}
