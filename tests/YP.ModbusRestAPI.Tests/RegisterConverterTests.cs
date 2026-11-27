using YP.ModbusRestAPI.Core.DataTypes;
using Xunit;

namespace YP.ModbusRestAPI.Tests;

public class RegisterConverterTests
{
    [Fact]
    public void UInt16_ShouldRoundTrip()
    {
        var registers = RegisterConverter.ConvertToRegisters((ushort)0xABCD, DataType.UInt16, ByteOrder.ABCD);
        Assert.Single(registers);
        Assert.Equal((ushort)0xABCD, registers[0]);
        Assert.Equal((ushort)0xABCD, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16));
    }

    [Theory]
    [InlineData(ByteOrder.ABCD, 0x1234, 0x5678)]
    [InlineData(ByteOrder.BADC, 0x5678, 0x1234)]
    [InlineData(ByteOrder.CDAB, 0x3412, 0x7856)]
    [InlineData(ByteOrder.DCBA, 0x7856, 0x3412)]
    public void Int32_AllByteOrders_ShouldDecodeSameValue(ByteOrder order, ushort r0, ushort r1)
    {
        var value = RegisterConverter.ConvertFromRegisters(new[] { r0, r1 }, DataType.Int32, order);
        Assert.Equal(0x12345678, value);
    }

    [Fact]
    public void CDAB_PlusSwapHighLow_ShouldEqualDCBA()
    {
        // CDAB 是字节交换，再叠加高低字交换后应完全等价于 DCBA
        // 0x12345678 在 DCBA 布局下表示为寄存器 [0x7856, 0x3412]
        var registers = new ushort[] { 0x7856, 0x3412 };

        var cdabSwapped = RegisterConverter.ConvertFromRegisters(registers, DataType.Int32, ByteOrder.CDAB, swapHighLow: true);
        var dcba = RegisterConverter.ConvertFromRegisters(registers, DataType.Int32, ByteOrder.DCBA);
        Assert.Equal(dcba, cdabSwapped);
        Assert.Equal(0x12345678, cdabSwapped);

        // 编码方向同样等价
        var encoded1 = RegisterConverter.ConvertToRegisters(0x12345678, DataType.Int32, ByteOrder.CDAB, swapHighLow: true);
        var encoded2 = RegisterConverter.ConvertToRegisters(0x12345678, DataType.Int32, ByteOrder.DCBA);
        Assert.Equal(encoded2, encoded1);
    }

    [Fact]
    public void ABCD_PlusSwapHighLow_ShouldEqualBADC()
    {
        var registers = new ushort[] { 0x5678, 0x1234 };
        var value = RegisterConverter.ConvertFromRegisters(registers, DataType.Int32, ByteOrder.ABCD, swapHighLow: true);
        Assert.Equal(0x12345678, value);
    }

    [Fact]
    public void SwapHighLow_ShouldBeIdempotentForSingleRegister()
    {
        // 单寄存器类型（Int16/UInt16）不受高低字交换影响
        var registers = new ushort[] { 0xABCD };
        Assert.Equal((ushort)0xABCD,
            RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16, ByteOrder.ABCD, swapHighLow: true));
    }

    [Fact]
    public void SwapHighLow_ShouldRoundTrip_InAllCombinations()
    {
        foreach (ByteOrder order in Enum.GetValues<ByteOrder>())
        {
            var registers = RegisterConverter.ConvertToRegisters(12345.678f, DataType.Float32, order, swapHighLow: true);
            var value = RegisterConverter.ConvertFromRegisters(registers, DataType.Float32, order, swapHighLow: true);
            Assert.Equal(12345.678f, value);
        }
    }

    [Fact]
    public void Float32_ShouldRoundTrip_InAllByteOrders()
    {
        foreach (ByteOrder order in Enum.GetValues<ByteOrder>())
        {
            var registers = RegisterConverter.ConvertToRegisters(25.5f, DataType.Float32, order);
            Assert.Equal(2, registers.Length);
            var value = RegisterConverter.ConvertFromRegisters(registers, DataType.Float32, order);
            Assert.Equal(25.5f, value);
        }
    }

    [Fact]
    public void Float64_ShouldRoundTrip()
    {
        var registers = RegisterConverter.ConvertToRegisters(3.141592653589793, DataType.Float64, ByteOrder.ABCD);
        Assert.Equal(4, registers.Length);
        Assert.Equal(3.141592653589793, RegisterConverter.ConvertFromRegisters(registers, DataType.Float64));
    }

    [Fact]
    public void Bool_ShouldExtractBitByIndex()
    {
        var registers = new ushort[] { 0x0008, 0x8000 }; // 寄存器0 bit3，寄存器1 bit15
        Assert.Equal(true, RegisterConverter.ConvertFromRegisters(registers, DataType.Bool, bitIndex: 3));
        Assert.Equal(false, RegisterConverter.ConvertFromRegisters(registers, DataType.Bool, bitIndex: 2));
        Assert.Equal(true, RegisterConverter.ConvertFromRegisters(registers, DataType.Bool, bitIndex: 31));
    }

    [Fact]
    public void String_ShouldRoundTripWithTrailingZeroTrimmed()
    {
        var registers = RegisterConverter.ConvertToRegisters("ABC", DataType.String, ByteOrder.ABCD, 2);
        Assert.Equal(2, registers.Length);
        Assert.Equal("ABC", RegisterConverter.ConvertFromRegisters(registers, DataType.String));
    }

    [Fact]
    public void String_CDAB_ShouldSwapBytesWithinEachRegister()
    {
        // 设备按字内小端存储：寄存器内低字节在前。
        // NZ0C000030 的标准大端寄存器为 [0x4E5A,0x3043,0x3030,0x3030,0x3330]，
        // 按 CDAB 解码后应得到 ZNC0000003。
        var registers = new ushort[] { 0x4E5A, 0x3043, 0x3030, 0x3030, 0x3330 };
        Assert.Equal("NZ0C000030", RegisterConverter.ConvertFromRegisters(registers, DataType.String, ByteOrder.ABCD));
        Assert.Equal("ZNC0000003", RegisterConverter.ConvertFromRegisters(registers, DataType.String, ByteOrder.CDAB));
    }

    [Theory]
    [InlineData(DataType.UInt16, 1)]
    [InlineData(DataType.Int32, 2)]
    [InlineData(DataType.Float64, 4)]
    public void GetRegisterCount_ShouldInferByType(DataType type, int expected)
        => Assert.Equal(expected, RegisterConverter.GetRegisterCount(type));
}
