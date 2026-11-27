using YP.ModbusRestAPI.Core.Configuration;
using YP.ModbusRestAPI.Core.DataTypes;
using YP.ModbusRestAPI.Core.Protocol;

namespace YP.ModbusRestAPI.Core.Services;

/// <summary>
/// 一次合并读取窗口：同一功能码、同一连续地址区间内的若干点位。
/// Start/Quantity 是实际发给从站的读取范围，点位在其中的偏移由各自 Address 决定。
/// </summary>
public sealed record ReadWindow(
    ModbusFunctionCode FunctionCode,
    ushort Start,
    ushort Quantity,
    IReadOnlyList<PointOptions> Points);

/// <summary>
/// 批量读取规划器：按功能码分组、按地址排序，把相邻或重叠的点位合并为尽可能少的读取窗口，
/// 从而减少 Modbus TCP 往返次数。点位本身不被改写，解析仍按各点位自身配置独立进行。
/// </summary>
public static class ReadBatchPlanner
{
    /// <summary>单次读寄存器上限（功能码 03/04）。</summary>
    public const int MaxRegistersPerRead = 125;

    /// <summary>单次读位上限（功能码 01/02）。</summary>
    public const int MaxBitsPerRead = 2000;

    /// <summary>
    /// 生成合并读取窗口。
    /// </summary>
    /// <param name="points">待读取的点位集合。</param>
    /// <param name="maxGap">允许合并的最大地址空隙（以寄存器或位为单位），默认 16。
    /// 空隙超过该值的点位会拆成独立窗口，避免为少量数据读取大段无关地址。</param>
    public static IReadOnlyList<ReadWindow> Plan(IEnumerable<PointOptions> points, int maxGap = 16)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (maxGap < 0) throw new ArgumentOutOfRangeException(nameof(maxGap));

        var windows = new List<ReadWindow>();

        foreach (var group in points.GroupBy(p => p.FunctionCode))
        {
            bool isBit = group.Key is ModbusFunctionCode.ReadCoils or ModbusFunctionCode.ReadDiscreteInputs;
            int limit = isBit ? MaxBitsPerRead : MaxRegistersPerRead;

            var current = new List<PointOptions>();
            int start = 0;
            int end = -1;

            foreach (var point in group.OrderBy(p => p.Address))
            {
                int length = GetLength(point, isBit);
                if (length <= 0) continue;

                int pointStart = point.Address;
                long pointEnd = (long)pointStart + length - 1;

                if (current.Count > 0)
                {
                    int newStart = Math.Min(start, pointStart);
                    long newEnd = Math.Max(end, pointEnd);
                    bool fits = newEnd - newStart + 1 <= limit;
                    bool closeEnough = pointStart <= (long)end + 1 + maxGap;

                    if (!fits || !closeEnough)
                    {
                        windows.Add(CreateWindow(group.Key, start, end, current));
                        current = new List<PointOptions>();
                        start = pointStart;
                        end = (int)pointEnd;
                    }
                    else
                    {
                        start = newStart;
                        end = (int)newEnd;
                    }
                }
                else
                {
                    start = pointStart;
                    end = (int)pointEnd;
                }

                current.Add(point);
            }

            if (current.Count > 0)
                windows.Add(CreateWindow(group.Key, start, end, current));
        }

        return windows;
    }

    /// <summary>点位占用的寄存器数；位类型固定为 1。</summary>
    public static int GetLength(PointOptions point, bool isBit)
        => isBit ? 1 : RegisterConverter.GetRegisterCount(point.DataType, point.RegisterCount);

    private static ReadWindow CreateWindow(ModbusFunctionCode fc, int start, int end, List<PointOptions> points)
        => new(fc, (ushort)start, (ushort)Math.Min(ushort.MaxValue, end - start + 1), points);
}
