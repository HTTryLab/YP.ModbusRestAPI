using YP.ModbusRestAPI.Core.DataTypes;
using Xunit;

namespace YP.ModbusRestAPI.Tests;

public class ValueTransformTests
{
    [Fact]
    public void BitReverse_ShouldReverseBitOrder()
    {
        var t = new ValueTransformOptions { BitReverse = true };
        Assert.Equal((ushort)0x8000, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x0001 }, DataType.UInt16, transform: t));
        Assert.Equal((ushort)0x0001, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x8000 }, DataType.UInt16, transform: t));
    }

    [Fact]
    public void NibbleSwap_ShouldSwapHalves()
    {
        var t = new ValueTransformOptions { NibbleSwap = true };
        Assert.Equal((ushort)0x2143, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x1234 }, DataType.UInt16, transform: t));
    }

    [Fact]
    public void BitReverse_And_NibbleSwap_Combined_ShouldRoundTrip()
    {
        var t = new ValueTransformOptions { BitReverse = true, NibbleSwap = true };
        foreach (ushort v in new ushort[] { 0x0001, 0x1234, 0xABCD, 0xFFFF, 0x00F0 })
        {
            var registers = RegisterConverter.ConvertToRegisters(v, DataType.UInt16, transform: t);
            Assert.Equal(v, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16, transform: t));
        }
    }

    [Fact]
    public void Bcd_ShouldDecode8421AndRoundTrip()
    {
        var t = new ValueTransformOptions { Bcd = true };
        Assert.Equal((ushort)1234, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x1234 }, DataType.UInt16, transform: t));

        var registers = RegisterConverter.ConvertToRegisters(1234, DataType.UInt16, transform: t);
        Assert.Equal((ushort)0x1234, registers[0]);
        Assert.Equal((ushort)1234, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16, transform: t));
    }

    [Fact]
    public void Gray_ShouldDecodeAndRoundTrip()
    {
        var t = new ValueTransformOptions { Gray = true };
        Assert.Equal((ushort)7, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x0004 }, DataType.UInt16, transform: t));

        var registers = RegisterConverter.ConvertToRegisters(7, DataType.UInt16, transform: t);
        Assert.Equal((ushort)0x0004, registers[0]);
        Assert.Equal((ushort)7, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16, transform: t));
    }

    [Fact]
    public void ByteIndex_ShouldExtractHighOrLowByte()
    {
        var registers = new ushort[] { 0x1234 };
        Assert.Equal((ushort)0x12, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16,
            transform: new ValueTransformOptions { ByteIndex = 0 }));
        Assert.Equal((ushort)0x34, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16,
            transform: new ValueTransformOptions { ByteIndex = 1 }));
    }

    [Fact]
    public void ByteIndex_Write_ShouldOnlyChangeTargetByte()
    {
        var t = new ValueTransformOptions { ByteIndex = 1 };
        var original = new ushort[] { 0x1234 };
        var registers = RegisterConverter.ConvertToRegisters((ushort)0xAB, DataType.UInt16,
            transform: t, originalRegisters: original);
        Assert.Equal((ushort)0x12AB, registers[0]);
    }

    [Fact]
    public void BitField_ShouldExtractConsecutiveBits()
    {
        var t = new ValueTransformOptions { BitFieldStart = 4, BitFieldLength = 4 };
        Assert.Equal((ushort)0x0C, RegisterConverter.ConvertFromRegisters(new ushort[] { 0xABC5 }, DataType.UInt16, transform: t));
    }

    [Fact]
    public void BitField_Write_ShouldNotOverwriteOtherBits()
    {
        var t = new ValueTransformOptions { BitFieldStart = 4, BitFieldLength = 4 };
        var original = new ushort[] { 0xABC5 };
        var registers = RegisterConverter.ConvertToRegisters((ushort)0x3, DataType.UInt16,
            transform: t, originalRegisters: original);
        Assert.Equal((ushort)0xAB35, registers[0]);
    }

    [Fact]
    public void Invert_ShouldFlipBoolBothWays()
    {
        var t = new ValueTransformOptions { Invert = true };
        Assert.Equal(false, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x0001 }, DataType.Bool, transform: t));
        Assert.Equal(true, RegisterConverter.ConvertFromRegisters(new ushort[] { 0x0000 }, DataType.Bool, transform: t));

        var registers = RegisterConverter.ConvertToRegisters(true, DataType.Bool, transform: t);
        Assert.Equal((ushort)0, registers[0]);
    }

    [Fact]
    public void AllTransforms_Combined_ShouldRoundTrip()
    {
        var t = new ValueTransformOptions
        {
            BitReverse = true, NibbleSwap = true, Bcd = true
        };
        var registers = RegisterConverter.ConvertToRegisters(258, DataType.UInt16,
            ByteOrder.CDAB, swapHighLow: true, transform: t);
        Assert.Equal((ushort)258, RegisterConverter.ConvertFromRegisters(registers, DataType.UInt16,
            ByteOrder.CDAB, swapHighLow: true, transform: t));
    }

    [Fact]
    public void ByteOrder_CombinedWithBitTransforms_ShouldRoundTripForFloat()
    {
        foreach (ByteOrder order in Enum.GetValues<ByteOrder>())
        {
            var t = new ValueTransformOptions { BitReverse = true, NibbleSwap = true };
            var registers = RegisterConverter.ConvertToRegisters(25.5f, DataType.Float32, order,
                swapHighLow: true, transform: t);
            Assert.Equal(25.5f, RegisterConverter.ConvertFromRegisters(registers, DataType.Float32, order,
                swapHighLow: true, transform: t));
        }
    }
}
