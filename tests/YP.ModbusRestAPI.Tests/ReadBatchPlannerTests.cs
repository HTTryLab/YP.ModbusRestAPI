using YP.ModbusRestAPI.Core.Configuration;
using YP.ModbusRestAPI.Core.DataTypes;
using YP.ModbusRestAPI.Core.Protocol;
using YP.ModbusRestAPI.Core.Services;
using Xunit;

namespace YP.ModbusRestAPI.Tests;

/// <summary>验证批量读取的区间合并规划：相邻合并、重叠保留、超限拆分、跨功能码隔离。</summary>
public class ReadBatchPlannerTests
{
    private static PointOptions P(string name, int address, DataType type = DataType.UInt16,
        ModbusFunctionCode fc = ModbusFunctionCode.ReadHoldingRegisters)
        => new() { Name = name, Address = (ushort)address, DataType = type, FunctionCode = fc };

    [Fact]
    public void AdjacentPoints_ShouldMergeIntoOneWindow()
    {
        var windows = ReadBatchPlanner.Plan(new[] { P("A", 0), P("B", 1), P("C", 2) });

        Assert.Single(windows);
        Assert.Equal(0, windows[0].Start);
        Assert.Equal(3, windows[0].Quantity);
        Assert.Equal(3, windows[0].Points.Count);
    }

    [Fact]
    public void OverlappingPoints_ShouldMergeAndKeepAllPoints()
    {
        // A 占寄存器 0；B 为 Float32 占 1~2；C 占 2，与 B 重叠
        var windows = ReadBatchPlanner.Plan(new[] { P("A", 0), P("B", 1, DataType.Float32), P("C", 2) });

        Assert.Single(windows);
        Assert.Equal(0, windows[0].Start);
        Assert.Equal(3, windows[0].Quantity);
        Assert.Equal(new[] { "A", "B", "C" }, windows[0].Points.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void UnsortedInput_ShouldSortByAddressBeforeMerging()
    {
        var windows = ReadBatchPlanner.Plan(new[] { P("C", 2), P("A", 0), P("B", 1) });

        Assert.Single(windows);
        Assert.Equal(new[] { "A", "B", "C" }, windows[0].Points.Select(p => p.Name).ToArray());
    }

    [Fact]
    public void SmallGap_ShouldMerge_ButLargeGap_ShouldSplit()
    {
        var near = ReadBatchPlanner.Plan(new[] { P("A", 0), P("B", 5) });
        Assert.Single(near);
        Assert.Equal(6, near[0].Quantity);

        var far = ReadBatchPlanner.Plan(new[] { P("A", 0), P("B", 100) });
        Assert.Equal(2, far.Count);
    }

    [Fact]
    public void DifferentFunctionCodes_ShouldNeverMerge()
    {
        var windows = ReadBatchPlanner.Plan(new[]
        {
            P("Holding", 0),
            P("Input", 1, fc: ModbusFunctionCode.ReadInputRegisters),
            P("Coil", 2, fc: ModbusFunctionCode.ReadCoils)
        });

        Assert.Equal(3, windows.Count);
        Assert.All(windows, w => Assert.Single(w.Points));
    }

    [Fact]
    public void BitPoints_ShouldMergeUsingBitLimit()
    {
        var points = Enumerable.Range(0, 10)
            .Select(i => P($"C{i}", i, fc: ModbusFunctionCode.ReadCoils))
            .ToArray();

        var windows = ReadBatchPlanner.Plan(points);

        Assert.Single(windows);
        Assert.Equal(10, windows[0].Quantity);
        Assert.Equal(10, windows[0].Points.Count);
    }

    [Fact]
    public void LongRange_ShouldSplitAtProtocolLimit()
    {
        var points = Enumerable.Range(0, 200).Select(i => P($"R{i}", i)).ToArray();

        var windows = ReadBatchPlanner.Plan(points, maxGap: 0);

        Assert.Equal(2, windows.Count);
        Assert.Equal(ReadBatchPlanner.MaxRegistersPerRead, windows[0].Quantity);
        Assert.Equal(75, windows[1].Quantity);
    }

    [Fact]
    public void EmptyInput_ShouldProduceNoWindows()
    {
        Assert.Empty(ReadBatchPlanner.Plan(Array.Empty<PointOptions>()));
    }
}
