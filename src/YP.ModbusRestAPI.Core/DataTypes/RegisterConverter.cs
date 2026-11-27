using System.Buffers.Binary;
using System.Text;

namespace YP.ModbusRestAPI.Core.DataTypes;

/// <summary>
/// 寄存器数组与 .NET 数据类型之间的双向转换。
/// 支持四种字节序/字序、可叠加的高低字交换，以及位反转/半字节交换/BCD/格雷码/字节与位域提取。
/// 所有变换均为可逆对合，读写共用同一套重排逻辑但按相反顺序还原。
/// </summary>
public static class RegisterConverter
{
    /// <summary>按数据类型推断所需寄存器数量；String 或未配置时使用参数值。</summary>
    public static int GetRegisterCount(DataType type, int configured = 0)
    {
        if (configured > 0) return configured;
        return type switch
        {
            DataType.Bool or DataType.Int16 or DataType.UInt16 => 1,
            DataType.Int32 or DataType.UInt32 or DataType.Float32 => 2,
            DataType.Int64 or DataType.UInt64 or DataType.Float64 => 4,
            DataType.String => 1,
            _ => 1
        };
    }

    /// <summary>
    /// 把寄存器数组解析为指定类型的 .NET 值。
    /// swapHighLow 叠加高低字交换，与 ByteOrder 以异或方式组合（CDAB + true == DCBA）。
    /// transform 叠加可选的高低位转换管线，各开关默认关闭。
    /// </summary>
    public static object ConvertFromRegisters(
        ushort[] registers, DataType type, ByteOrder order = ByteOrder.ABCD,
        int bitIndex = 0, bool swapHighLow = false, ValueTransformOptions? transform = null)
    {
        ArgumentNullException.ThrowIfNull(registers);
        if (registers.Length == 0) throw new ArgumentException("寄存器数组不能为空", nameof(registers));

        byte[] be = Reorder(ToBytes(registers), order, swapHighLow);
        DecodeBitTransforms(be, transform);

        if (type == DataType.Bool)
        {
            bool result;
            if (transform?.ByteIndex >= 0)
            {
                result = (be[transform.ByteIndex] & 1) != 0;
            }
            else if (transform?.BitFieldStart >= 0)
            {
                result = ExtractBitField(be, transform.BitFieldStart, transform.BitFieldLength) != 0;
            }
            else
            {
                int regIndex = bitIndex / 16;
                int bitInReg = bitIndex % 16;
                if (regIndex >= registers.Length)
                    throw new ArgumentOutOfRangeException(nameof(bitIndex), "位索引超出所读取的寄存器范围");
                result = (registers[regIndex] & (1 << bitInReg)) != 0;
            }
            return transform?.Invert == true ? !result : result;
        }

        if (transform?.ByteIndex >= 0)
        {
            if (transform.ByteIndex >= be.Length)
                throw new ArgumentOutOfRangeException(nameof(transform), "ByteIndex 超出寄存器字节范围");
            return (ushort)be[transform.ByteIndex];
        }

        if (transform?.BitFieldStart >= 0)
        {
            ValidateBitField(transform, be.Length * 8);
            return (ushort)ExtractBitField(be, transform.BitFieldStart, transform.BitFieldLength);
        }

        int required = MinimumByteLength(type);
        if (be.Length < required)
            throw new InvalidOperationException($"数据类型 {type} 至少需要 {required / 2} 个寄存器，实际只有 {registers.Length} 个");

        if (transform is not null && IsIntegerType(type))
        {
            if (transform.Gray) be = ApplyGray(be, required, encode: false);
            if (transform.Bcd) be = BcdToBinaryBytes(be, required);
        }

        return type switch
        {
            DataType.Int16 => BinaryPrimitives.ReadInt16BigEndian(be.AsSpan(0, 2)),
            DataType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(be.AsSpan(0, 2)),
            DataType.Int32 => BinaryPrimitives.ReadInt32BigEndian(be.AsSpan(0, 4)),
            DataType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(be.AsSpan(0, 4)),
            DataType.Int64 => BinaryPrimitives.ReadInt64BigEndian(be.AsSpan(0, 8)),
            DataType.UInt64 => BinaryPrimitives.ReadUInt64BigEndian(be.AsSpan(0, 8)),
            DataType.Float32 => BinaryPrimitives.ReadSingleBigEndian(be.AsSpan(0, 4)),
            DataType.Float64 => BinaryPrimitives.ReadDoubleBigEndian(be.AsSpan(0, 8)),
            DataType.String => DecodeString(be),
            _ => throw new NotSupportedException($"不支持的数据类型 {type}")
        };
    }

    /// <summary>
    /// 把 .NET 值编码为寄存器数组。Bool 单寄存器时最低位表示值；带提取类配置时需要原始寄存器做读-改-写。
    /// transform 与 swapHighLow 的语义与 ConvertFromRegisters 一致，写操作按相反顺序还原。
    /// </summary>
    public static ushort[] ConvertToRegisters(
        object value, DataType type, ByteOrder order = ByteOrder.ABCD,
        int registerCount = 0, bool swapHighLow = false,
        ValueTransformOptions? transform = null, ushort[]? originalRegisters = null)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (type == DataType.Bool)
        {
            bool b = Convert.ToBoolean(value);
            if (transform?.Invert == true) b = !b;

            if (transform?.HasExtraction == true)
            {
                byte[] baseBytes = GetTransformedBytes(originalRegisters, Math.Max(registerCount, 1), order, swapHighLow, transform);
                if (transform.ByteIndex >= 0)
                    baseBytes[transform.ByteIndex] = (byte)(b ? 1 : 0);
                else
                    InsertBitField(baseBytes, transform.BitFieldStart, transform.BitFieldLength, b ? 1UL : 0UL);
                return FinalizeRegisters(baseBytes, order, swapHighLow, transform, Math.Max(registerCount, 1));
            }

            return new[] { (ushort)(b ? 1 : 0) };
        }

        byte[] be;
        switch (type)
        {
            case DataType.Int16:
                be = new byte[2]; BinaryPrimitives.WriteInt16BigEndian(be, Convert.ToInt16(value)); break;
            case DataType.UInt16:
                be = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(be, Convert.ToUInt16(value)); break;
            case DataType.Int32:
                be = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(be, Convert.ToInt32(value)); break;
            case DataType.UInt32:
                be = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(be, Convert.ToUInt32(value)); break;
            case DataType.Int64:
                be = new byte[8]; BinaryPrimitives.WriteInt64BigEndian(be, Convert.ToInt64(value)); break;
            case DataType.UInt64:
                be = new byte[8]; BinaryPrimitives.WriteUInt64BigEndian(be, Convert.ToUInt64(value)); break;
            case DataType.Float32:
                be = new byte[4]; BinaryPrimitives.WriteSingleBigEndian(be, Convert.ToSingle(value)); break;
            case DataType.Float64:
                be = new byte[8]; BinaryPrimitives.WriteDoubleBigEndian(be, Convert.ToDouble(value)); break;
            case DataType.String:
                int bytes = Math.Max(1, registerCount) * 2;
                be = new byte[bytes];
                byte[] src = Encoding.ASCII.GetBytes(Convert.ToString(value) ?? string.Empty);
                Array.Copy(src, be, Math.Min(src.Length, be.Length));
                break;
            default:
                throw new NotSupportedException($"不支持的数据类型 {type}");
        }

        int dataLen = be.Length;
        if (transform is not null && IsIntegerType(type))
        {
            if (transform.Bcd) be = BinaryToBcdBytes(be, dataLen);
            if (transform.Gray) be = ApplyGray(be, dataLen, encode: true);
        }

        if (transform?.HasExtraction == true)
        {
            byte[] baseBytes = GetTransformedBytes(originalRegisters, Math.Max(registerCount, dataLen / 2), order, swapHighLow, transform);
            if (transform.ByteIndex >= 0)
                baseBytes[transform.ByteIndex] = (byte)(ReadUnsigned(be, dataLen) & 0xFF);
            else
                InsertBitField(baseBytes, transform.BitFieldStart, transform.BitFieldLength, ReadUnsigned(be, dataLen));
            be = baseBytes;
        }

        return FinalizeRegisters(be, order, swapHighLow, transform, registerCount);
    }

    private static int MinimumByteLength(DataType type) => type switch
    {
        DataType.Bool or DataType.Int16 or DataType.UInt16 => 2,
        DataType.Int32 or DataType.UInt32 or DataType.Float32 => 4,
        DataType.Int64 or DataType.UInt64 or DataType.Float64 => 8,
        DataType.String => 2,
        _ => 2
    };

    private static bool IsIntegerType(DataType type) => type is
        DataType.Int16 or DataType.UInt16 or DataType.Int32 or DataType.UInt32 or DataType.Int64 or DataType.UInt64;

    private static byte[] ToBytes(ushort[] registers)
    {
        var bytes = new byte[registers.Length * 2];
        for (int i = 0; i < registers.Length; i++)
        {
            bytes[i * 2] = (byte)(registers[i] >> 8);
            bytes[i * 2 + 1] = (byte)registers[i];
        }
        return bytes;
    }

    /// <summary>
    /// 在四种布局间互换，并叠加可选的高低字交换。各变换均为自反（对合），因此编解码共用。
    /// 字交换以异或方式与 ByteOrder 自带的字序组合：CDAB + swapHighLow == DCBA。
    /// </summary>
    private static byte[] Reorder(byte[] source, ByteOrder order, bool swapHighLow)
    {
        bool orderSwapsWords = order is ByteOrder.BADC or ByteOrder.DCBA;
        bool swapBytes = order is ByteOrder.CDAB or ByteOrder.DCBA;
        bool swapWords = orderSwapsWords ^ swapHighLow;

        if (!swapWords && !swapBytes) return source;

        int wordCount = source.Length / 2;
        var result = new byte[source.Length];

        for (int w = 0; w < wordCount; w++)
        {
            int srcWord = swapWords ? wordCount - 1 - w : w;
            byte hi = source[srcWord * 2];
            byte lo = source[srcWord * 2 + 1];
            if (swapBytes) (hi, lo) = (lo, hi);
            result[w * 2] = hi;
            result[w * 2 + 1] = lo;
        }
        return result;
    }

    /// <summary>读方向位级变换：先半字节交换，再按字位反转。</summary>
    private static void DecodeBitTransforms(byte[] be, ValueTransformOptions? t)
    {
        if (t?.NibbleSwap == true)
            for (int i = 0; i < be.Length; i++) be[i] = SwapNibbles(be[i]);

        if (t?.BitReverse == true)
            for (int w = 0; w + 1 < be.Length; w += 2)
            {
                ushort v = (ushort)((be[w] << 8) | be[w + 1]);
                v = ReverseBits16(v);
                be[w] = (byte)(v >> 8);
                be[w + 1] = (byte)v;
            }
    }

    /// <summary>写方向位级变换：顺序与读方向严格相反。</summary>
    private static void EncodeBitTransforms(byte[] be, ValueTransformOptions? t)
    {
        if (t?.BitReverse == true)
            for (int w = 0; w + 1 < be.Length; w += 2)
            {
                ushort v = (ushort)((be[w] << 8) | be[w + 1]);
                v = ReverseBits16(v);
                be[w] = (byte)(v >> 8);
                be[w + 1] = (byte)v;
            }

        if (t?.NibbleSwap == true)
            for (int i = 0; i < be.Length; i++) be[i] = SwapNibbles(be[i]);
    }

    private static byte SwapNibbles(byte b) => (byte)((b << 4) | (b >> 4));

    private static ushort ReverseBits16(ushort v)
    {
        v = (ushort)(((v & 0x5555) << 1) | ((v >> 1) & 0x5555));
        v = (ushort)(((v & 0x3333) << 2) | ((v >> 2) & 0x3333));
        v = (ushort)(((v & 0x0F0F) << 4) | ((v >> 4) & 0x0F0F));
        return (ushort)((v << 8) | (v >> 8));
    }

    private static void ValidateBitField(ValueTransformOptions t, int totalBits)
    {
        if (t.BitFieldLength is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(t), "BitFieldLength 必须在 1~16 之间");
        if (t.BitFieldStart < 0 || t.BitFieldStart + t.BitFieldLength > totalBits)
            throw new ArgumentOutOfRangeException(nameof(t), "位域超出寄存器范围");
    }

    private static ulong ExtractBitField(byte[] be, int start, int length)
    {
        ulong v = ReadUnsigned(be, be.Length);
        return (v >> start) & ((1UL << length) - 1);
    }

    private static void InsertBitField(byte[] be, int start, int length, ulong value)
    {
        ulong mask = ((1UL << length) - 1) << start;
        ulong v = ReadUnsigned(be, be.Length);
        v = (v & ~mask) | ((value << start) & mask);
        for (int i = be.Length - 1; i >= 0; i--)
        {
            be[i] = (byte)(v & 0xFF);
            v >>= 8;
        }
    }

    private static ulong ReadUnsigned(byte[] be, int length)
    {
        ulong v = 0;
        int n = Math.Min(length, 8);
        for (int i = 0; i < n; i++) v = (v << 8) | be[i];
        return v;
    }

    private static byte[] BcdToBinaryBytes(byte[] source, int length)
    {
        ulong dec = 0;
        for (int i = 0; i < length; i++)
            dec = dec * 100 + (ulong)((source[i] >> 4) * 10 + (source[i] & 0x0F));

        var result = (byte[])source.Clone();
        ulong v = dec;
        for (int i = length - 1; i >= 0; i--)
        {
            result[i] = (byte)(v & 0xFF);
            v >>= 8;
        }
        return result;
    }

    private static byte[] BinaryToBcdBytes(byte[] source, int length)
    {
        ulong v = 0;
        for (int i = 0; i < length; i++) v = (v << 8) | source[i];

        var result = (byte[])source.Clone();
        for (int i = length - 1; i >= 0; i--)
        {
            int twoDigits = (int)(v % 100);
            v /= 100;
            result[i] = (byte)(((twoDigits / 10) << 4) | (twoDigits % 10));
        }
        return result;
    }

    private static ulong GrayToBinary(ulong gray)
    {
        ulong v = gray;
        v ^= v >> 32; v ^= v >> 16; v ^= v >> 8; v ^= v >> 4; v ^= v >> 2; v ^= v >> 1;
        return v;
    }

    private static byte[] ApplyGray(byte[] source, int length, bool encode)
    {
        ulong v = 0;
        for (int i = 0; i < length; i++) v = (v << 8) | source[i];
        ulong r = encode ? v ^ (v >> 1) : GrayToBinary(v);

        var result = (byte[])source.Clone();
        for (int i = length - 1; i >= 0; i--)
        {
            result[i] = (byte)(r & 0xFF);
            r >>= 8;
        }
        return result;
    }

    private static byte[] GetTransformedBytes(ushort[]? original, int registerCount,
        ByteOrder order, bool swapHighLow, ValueTransformOptions transform)
    {
        ushort[] regs = original is { Length: > 0 } ? original : new ushort[Math.Max(registerCount, 1)];
        byte[] be = Reorder(ToBytes(regs), order, swapHighLow);
        DecodeBitTransforms(be, transform);
        return be;
    }

    private static ushort[] FinalizeRegisters(byte[] be, ByteOrder order, bool swapHighLow,
        ValueTransformOptions? transform, int registerCount)
    {
        EncodeBitTransforms(be, transform);
        byte[] raw = Reorder(be, order, swapHighLow);
        int count = Math.Max(registerCount, raw.Length / 2);
        var registers = new ushort[count];
        for (int i = 0; i < raw.Length / 2; i++)
            registers[i] = (ushort)((raw[i * 2] << 8) | raw[i * 2 + 1]);
        return registers;
    }

    private static string DecodeString(byte[] bytes)
    {
        int end = bytes.Length;
        while (end > 0 && (bytes[end - 1] == 0x00 || bytes[end - 1] == 0x20)) end--;
        return Encoding.ASCII.GetString(bytes, 0, end);
    }
}
