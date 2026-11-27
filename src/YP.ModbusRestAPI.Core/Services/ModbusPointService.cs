using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YP.ModbusRestAPI.Core.Configuration;
using YP.ModbusRestAPI.Core.DataTypes;
using YP.ModbusRestAPI.Core.Protocol;

namespace YP.ModbusRestAPI.Core.Services;

/// <summary>点位读取结果。</summary>
public sealed record PointReadResult(
    string Device,
    string Point,
    bool Success,
    object? Value,
    string? Unit,
    string? Error,
    DateTimeOffset Timestamp)
{
    public static PointReadResult Ok(string device, string point, object? value, string? unit)
        => new(device, point, true, value, unit, null, DateTimeOffset.UtcNow);

    public static PointReadResult Fail(string device, string point, string error)
        => new(device, point, false, null, null, error, DateTimeOffset.UtcNow);
}

/// <summary>点位写入结果。</summary>
public sealed record PointWriteResult(string Device, string Point, bool Success, string? Error, DateTimeOffset Timestamp)
{
    public static PointWriteResult Ok(string device, string point) => new(device, point, true, null, DateTimeOffset.UtcNow);
    public static PointWriteResult Fail(string device, string point, string error) => new(device, point, false, error, DateTimeOffset.UtcNow);
}

/// <summary>设备连接状态快照。</summary>
public sealed record DeviceStatus(
    string Name,
    string Endpoint,
    byte UnitId,
    bool Connected,
    string? LastError,
    DateTimeOffset? LastSuccessAt,
    int PointCount,
    bool Enabled);

/// <summary>
/// 点位服务：把业务语义的点位名称转换为 Modbus 读写请求，并处理数据类型与缩放。
/// </summary>
public interface IModbusPointService
{
    IReadOnlyList<DeviceOptions> Devices { get; }
    DeviceOptions? GetDevice(string deviceName);
    PointOptions? GetPoint(string deviceName, string pointName);
    IReadOnlyList<DeviceStatus> GetDevicesStatus();

    Task<PointReadResult> ReadAsync(string deviceName, string pointName, CancellationToken ct = default);
    Task<IReadOnlyList<PointReadResult>> ReadAllAsync(string deviceName, CancellationToken ct = default);

    /// <summary>批量读取点位，相邻地址自动合并为一次 Modbus 请求。</summary>
    Task<IReadOnlyList<PointReadResult>> ReadPointsAsync(
        string deviceName, IReadOnlyList<string> pointNames, CancellationToken ct = default);

    Task<PointWriteResult> WriteAsync(string deviceName, string pointName, object? value, CancellationToken ct = default);
}

/// <inheritdoc />
public sealed class ModbusPointService : IModbusPointService
{
    private readonly Dictionary<string, DeviceOptions> _devices = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Dictionary<string, PointOptions>> _points =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly IModbusClientPool _pool;
    private readonly ILogger<ModbusPointService> _logger;

    public ModbusPointService(IOptions<ModbusOptions> options, IModbusClientPool pool, ILogger<ModbusPointService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _pool = pool ?? throw new ArgumentNullException(nameof(pool));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        foreach (var device in options.Value.Devices)
        {
            if (string.IsNullOrWhiteSpace(device.Name)) continue;
            if (!_devices.TryAdd(device.Name, device))
            {
                _logger.LogWarning("设备名称重复，点位索引忽略后一个: {Name}", device.Name);
                continue;
            }

            var pointMap = new Dictionary<string, PointOptions>(StringComparer.OrdinalIgnoreCase);
            foreach (var point in device.Points)
            {
                if (string.IsNullOrWhiteSpace(point.Name)) continue;
                if (!pointMap.TryAdd(point.Name, point))
                    _logger.LogWarning("点位名称重复，已忽略后一个: {Device}/{Point}", device.Name, point.Name);
            }
            _points[device.Name] = pointMap;
        }
    }

    public IReadOnlyList<DeviceOptions> Devices => _devices.Values.ToList();

    public DeviceOptions? GetDevice(string deviceName)
        => _devices.TryGetValue(deviceName, out var device) ? device : null;

    public PointOptions? GetPoint(string deviceName, string pointName)
        => _points.TryGetValue(deviceName, out var map) && map.TryGetValue(pointName, out var point) ? point : null;

    public IReadOnlyList<DeviceStatus> GetDevicesStatus()
        => _devices.Values.Select(d =>
        {
            var client = _pool.GetClient(d.Name);
            return new DeviceStatus(d.Name, $"{d.Host}:{d.Port}", d.UnitId,
                client?.IsConnected ?? false, client?.LastError, client?.LastSuccessAt, d.Points.Count, d.Enabled);
        }).OrderBy(d => d.Name, StringComparer.Ordinal).ToList();

    public async Task<PointReadResult> ReadAsync(string deviceName, string pointName, CancellationToken ct = default)
    {
        if (!TryResolve(deviceName, pointName, out _, out var point, out var error))
            return PointReadResult.Fail(deviceName, pointName, error!);

        try
        {
            var client = _pool.GetClient(deviceName)
                ?? throw new InvalidOperationException($"设备 {deviceName} 未启用或连接池中不存在");
            object raw = await ReadPointRawAsync(client, point!, ct).ConfigureAwait(false);
            return ParsePoint(deviceName, point!, raw, point!.Address);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "读取点位失败 {Device}/{Point}", deviceName, pointName);
            return PointReadResult.Fail(deviceName, pointName, ex.Message);
        }
    }

    public Task<IReadOnlyList<PointReadResult>> ReadAllAsync(string deviceName, CancellationToken ct = default)
    {
        if (!_devices.TryGetValue(deviceName, out var device))
            return Task.FromResult<IReadOnlyList<PointReadResult>>(
                new[] { PointReadResult.Fail(deviceName, "*", $"设备 '{deviceName}' 不存在") });

        return ReadPointsAsync(deviceName, device.Points.Select(p => p.Name).ToArray(), ct);
    }

    /// <summary>
    /// 批量读取指定点位。按功能码分组、地址排序后合并相邻区间，
    /// 每个点位仍按自身数据类型、字节序与转换配置独立解析。
    /// </summary>
    public async Task<IReadOnlyList<PointReadResult>> ReadPointsAsync(
        string deviceName, IReadOnlyList<string> pointNames, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(pointNames);

        if (!_devices.TryGetValue(deviceName, out _))
            return new[] { PointReadResult.Fail(deviceName, "*", $"设备 '{deviceName}' 不存在") };

        var points = new List<PointOptions>(pointNames.Count);
        var results = new List<PointReadResult>(pointNames.Count);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in pointNames)
        {
            if (_points.TryGetValue(deviceName, out var map) && map.TryGetValue(name, out var point))
            {
                points.Add(point);
            }
            else if (unknown.Add(name))
            {
                results.Add(PointReadResult.Fail(deviceName, name, $"点位 '{name}' 不存在"));
            }
        }

        var client = _pool.GetClient(deviceName);
        if (client is null)
        {
            foreach (var p in points)
                results.Add(PointReadResult.Fail(deviceName, p.Name, $"设备 '{deviceName}' 未启用或连接池中不存在"));
            return OrderByRequest(deviceName, pointNames, results);
        }

        var windows = ReadBatchPlanner.Plan(points);
        int requestCount = 0;

        foreach (var window in windows)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                object raw = await ReadWindowRawAsync(client, window, ct, () => requestCount++).ConfigureAwait(false);
                foreach (var point in window.Points)
                    results.Add(SafeParse(deviceName, point, raw, window.Start));
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "合并读取失败 {Device} 功能码 {FunctionCode} 起始地址 {Address}",
                    deviceName, window.FunctionCode, window.Start);
                foreach (var point in window.Points)
                    results.Add(PointReadResult.Fail(deviceName, point.Name, ex.Message));
            }
        }

        _logger.LogInformation(
            "合并读取 {Device}: {PointCount} 个点位 → {RequestCount} 次 Modbus 请求（减少 {Saved} 次往返）",
            deviceName, points.Count, requestCount, Math.Max(0, points.Count - requestCount));

        return OrderByRequest(deviceName, pointNames, results);
    }

    private static IReadOnlyList<PointReadResult> OrderByRequest(
        string deviceName, IReadOnlyList<string> pointNames, List<PointReadResult> results)
    {
        var byName = new Dictionary<string, PointReadResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var result in results)
            byName.TryAdd(result.Point, result);

        var ordered = new List<PointReadResult>(pointNames.Count);
        foreach (var name in pointNames)
        {
            string pointName = name ?? "";
            ordered.Add(byName.TryGetValue(pointName, out var result)
                ? result
                : PointReadResult.Fail(deviceName, pointName, $"点位 '{pointName}' 不存在"));
        }
        return ordered;
    }

    private static async Task<object> ReadPointRawAsync(ModbusTcpClient client, PointOptions point, CancellationToken ct)
    {
        int count = RegisterConverter.GetRegisterCount(point.DataType, point.RegisterCount);

        if (point.FunctionCode == ModbusFunctionCode.ReadCoils)
            return await client.ReadCoilsAsync(point.Address, 1, ct).ConfigureAwait(false);
        if (point.FunctionCode == ModbusFunctionCode.ReadDiscreteInputs)
            return await client.ReadDiscreteInputsAsync(point.Address, 1, ct).ConfigureAwait(false);
        if (point.FunctionCode == ModbusFunctionCode.ReadHoldingRegisters)
            return await client.ReadHoldingRegistersAsync(point.Address, (ushort)count, ct).ConfigureAwait(false);
        if (point.FunctionCode == ModbusFunctionCode.ReadInputRegisters)
            return await client.ReadInputRegistersAsync(point.Address, (ushort)count, ct).ConfigureAwait(false);

        throw new InvalidOperationException($"功能码 {point.FunctionCode} 不支持读取");
    }

    private static async Task<object> ReadWindowRawAsync(
        ModbusTcpClient client, ReadWindow window, CancellationToken ct, Action onRequest)
    {
        bool isBit = window.FunctionCode is ModbusFunctionCode.ReadCoils or ModbusFunctionCode.ReadDiscreteInputs;
        int chunkSize = isBit ? ReadBatchPlanner.MaxBitsPerRead : ReadBatchPlanner.MaxRegistersPerRead;

        if (isBit)
        {
            var bits = new List<bool>(window.Quantity);
            for (int offset = 0; offset < window.Quantity; offset += chunkSize)
            {
                int chunk = Math.Min(chunkSize, window.Quantity - offset);
                ushort address = (ushort)(window.Start + offset);
                bool[] part = window.FunctionCode == ModbusFunctionCode.ReadCoils
                    ? await client.ReadCoilsAsync(address, (ushort)chunk, ct).ConfigureAwait(false)
                    : await client.ReadDiscreteInputsAsync(address, (ushort)chunk, ct).ConfigureAwait(false);
                onRequest();
                bits.AddRange(part);
            }
            return bits.ToArray();
        }

        if (window.FunctionCode is not (ModbusFunctionCode.ReadHoldingRegisters or ModbusFunctionCode.ReadInputRegisters))
            throw new InvalidOperationException($"功能码 {window.FunctionCode} 不支持读取");

        var registers = new List<ushort>(window.Quantity);
        for (int offset = 0; offset < window.Quantity; offset += chunkSize)
        {
            int chunk = Math.Min(chunkSize, window.Quantity - offset);
            ushort address = (ushort)(window.Start + offset);
            ushort[] part = window.FunctionCode == ModbusFunctionCode.ReadHoldingRegisters
                ? await client.ReadHoldingRegistersAsync(address, (ushort)chunk, ct).ConfigureAwait(false)
                : await client.ReadInputRegistersAsync(address, (ushort)chunk, ct).ConfigureAwait(false);
            onRequest();
            registers.AddRange(part);
        }
        return registers.ToArray();
    }

    private static PointReadResult SafeParse(string deviceName, PointOptions point, object raw, int windowStart)
    {
        try
        {
            return ParsePoint(deviceName, point, raw, windowStart);
        }
        catch (Exception ex)
        {
            return PointReadResult.Fail(deviceName, point.Name, ex.Message);
        }
    }

    private static PointReadResult ParsePoint(string deviceName, PointOptions point, object raw, int windowStart)
    {
        int offset = point.Address - windowStart;

        if (raw is bool[] bits)
        {
            if (offset < 0 || offset >= bits.Length)
                return PointReadResult.Fail(deviceName, point.Name, "点位地址超出读取窗口");
            object bitValue = bits[offset];
            if (point.Transform?.Invert == true) bitValue = !(bool)bitValue;
            return PointReadResult.Ok(deviceName, point.Name, ApplyScale(bitValue, point), point.Unit);
        }

        var registers = (ushort[])raw;
        int count = RegisterConverter.GetRegisterCount(point.DataType, point.RegisterCount);
        if (offset < 0 || offset + count > registers.Length)
            return PointReadResult.Fail(deviceName, point.Name, "点位地址超出读取窗口");

        var slice = new ushort[count];
        Array.Copy(registers, offset, slice, 0, count);
        object value = RegisterConverter.ConvertFromRegisters(slice, point.DataType, point.ByteOrder,
            point.BitIndex, point.SwapHighLow, point.Transform);
        return PointReadResult.Ok(deviceName, point.Name, ApplyScale(value, point), point.Unit);
    }

    public async Task<PointWriteResult> WriteAsync(string deviceName, string pointName, object? value, CancellationToken ct = default)
    {
        if (!TryResolve(deviceName, pointName, out var device, out var point, out var error))
            return PointWriteResult.Fail(deviceName, pointName, error!);

        if (!point!.Writable) return PointWriteResult.Fail(deviceName, pointName, "点位配置为只读");
        if (value is null) return PointWriteResult.Fail(deviceName, pointName, "写入值不能为空");

        try
        {
            var client = _pool.GetClient(deviceName)
                ?? throw new InvalidOperationException($"设备 {deviceName} 未启用或连接池中不存在");
            object normalized = ReverseScale(value, point);

            if (point.FunctionCode is ModbusFunctionCode.ReadCoils or ModbusFunctionCode.ReadDiscreteInputs)
            {
                bool coilValue = Convert.ToBoolean(normalized);
                if (point.Transform?.Invert == true) coilValue = !coilValue;
                await client.WriteSingleCoilAsync(point.Address, coilValue, ct).ConfigureAwait(false);
            }
            else if (point.DataType == DataType.Bool)
            {
                bool boolValue = Convert.ToBoolean(normalized);
                if (point.Transform?.Invert == true) boolValue = !boolValue;

                if (point.Transform?.HasExtraction == true)
                {
                    int count = RegisterConverter.GetRegisterCount(point.DataType, point.RegisterCount);
                    var original = await client.ReadHoldingRegistersAsync(point.Address, (ushort)count, ct).ConfigureAwait(false);
                    var updated = RegisterConverter.ConvertToRegisters(boolValue, point.DataType, point.ByteOrder,
                        count, point.SwapHighLow, point.Transform, original);
                    await client.WriteMultipleRegistersAsync(point.Address, updated, ct).ConfigureAwait(false);
                }
                else
                {
                    // 寄存器位点位：读-改-写，只改指定 bit，避免覆盖同寄存器其它位
                    var regs = await client.ReadHoldingRegistersAsync(point.Address, 1, ct).ConfigureAwait(false);
                    ushort mask = (ushort)(1 << point.BitIndex);
                    ushort updated = boolValue ? (ushort)(regs[0] | mask) : (ushort)(regs[0] & ~mask);
                    await client.WriteSingleRegisterAsync(point.Address, updated, ct).ConfigureAwait(false);
                }
            }
            else
            {
                int count = RegisterConverter.GetRegisterCount(point.DataType, point.RegisterCount);
                ushort[]? original = null;
                if (point.Transform?.HasExtraction == true)
                    original = await client.ReadHoldingRegistersAsync(point.Address, (ushort)count, ct).ConfigureAwait(false);
                var regs = RegisterConverter.ConvertToRegisters(normalized, point.DataType, point.ByteOrder,
                    count, point.SwapHighLow, point.Transform, original);
                if (regs.Length == 1)
                    await client.WriteSingleRegisterAsync(point.Address, regs[0], ct).ConfigureAwait(false);
                else
                    await client.WriteMultipleRegistersAsync(point.Address, regs, ct).ConfigureAwait(false);
            }

            return PointWriteResult.Ok(deviceName, pointName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "写入点位失败 {Device}/{Point}", deviceName, pointName);
            return PointWriteResult.Fail(deviceName, pointName, ex.Message);
        }
    }

    private bool TryResolve(string deviceName, string pointName,
        out DeviceOptions? device, out PointOptions? point, out string? error)
    {
        device = null;
        point = null;
        error = null;

        if (!_devices.TryGetValue(deviceName, out device))
        {
            error = $"设备 '{deviceName}' 不存在";
            return false;
        }
        if (!device.Enabled)
        {
            error = $"设备 '{deviceName}' 已禁用";
            return false;
        }
        if (!_points.TryGetValue(deviceName, out var map) || !map.TryGetValue(pointName, out point))
        {
            error = $"点位 '{pointName}' 在设备 '{deviceName}' 中不存在";
            return false;
        }
        return true;
    }

    private static object ApplyScale(object raw, PointOptions point)
    {
        if (raw is bool or string) return raw;
        double offset = point.Transform?.Offset ?? 0.0;
        if (point.Scale == 1.0 && offset == 0.0 && point.Decimals < 0) return raw;
        double value = Convert.ToDouble(raw, CultureInfo.InvariantCulture) * point.Scale + offset;
        return point.Decimals >= 0 ? Math.Round(value, point.Decimals) : value;
    }

    private static object ReverseScale(object value, PointOptions point)
    {
        if (value is bool or string) return value;
        double offset = point.Transform?.Offset ?? 0.0;
        if (point.Scale == 1.0 && offset == 0.0) return value;
        return (Convert.ToDouble(value, CultureInfo.InvariantCulture) - offset) / point.Scale;
    }
}
