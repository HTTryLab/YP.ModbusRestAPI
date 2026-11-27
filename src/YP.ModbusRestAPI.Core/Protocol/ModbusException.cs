namespace YP.ModbusRestAPI.Core.Protocol;

/// <summary>
/// Modbus 协议异常，携带从站返回的异常码。
/// </summary>
public class ModbusException : Exception
{
    /// <summary>从站返回的异常码。</summary>
    public ModbusExceptionCode Code { get; }

    /// <summary>触发异常的功能码。</summary>
    public ModbusFunctionCode? FunctionCode { get; }

    public ModbusException(ModbusExceptionCode code, string message, ModbusFunctionCode? functionCode = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
        FunctionCode = functionCode;
    }

    /// <summary>生成面向调用方的可读描述。</summary>
    public override string ToString() => $"{base.ToString()} [Modbus 异常码 0x{(byte)Code:X2}: {Code}]";
}
