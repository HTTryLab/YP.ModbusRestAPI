using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YP.ModbusRestAPI.Core.Configuration;
using YP.ModbusRestAPI.Core.Protocol;

namespace YP.ModbusRestAPI.Core.Services;

/// <summary>
/// 按设备名称缓存 Modbus TCP 客户端连接池。每个设备一个长连接实例，
/// 客户端内部串行化请求，避免同一连接上的事务交错。
/// </summary>
public interface IModbusClientPool : IAsyncDisposable
{
    /// <summary>按设备名获取客户端；设备不存在或未启用时返回 null。</summary>
    ModbusTcpClient? GetClient(string deviceName);

    /// <summary>已注册的设备名列表。</summary>
    IReadOnlyList<string> DeviceNames { get; }
}

/// <inheritdoc />
public sealed class ModbusClientPool : IModbusClientPool
{
    private readonly ConcurrentDictionary<string, ModbusTcpClient> _clients = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<ModbusClientPool> _logger;

    public ModbusClientPool(IOptions<ModbusOptions> options, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _logger = loggerFactory.CreateLogger<ModbusClientPool>();

        foreach (var device in options.Value.Devices)
        {
            if (!device.Enabled || string.IsNullOrWhiteSpace(device.Name)) continue;

            var client = new ModbusTcpClient(
                device.Host, device.Port, device.UnitId,
                device.TimeoutMs, device.Retries, device.RetryDelayMs,
                loggerFactory.CreateLogger<ModbusTcpClient>(),
                device.QueueTimeoutMs);

            if (!_clients.TryAdd(device.Name, client))
                _logger.LogWarning("设备名称重复，已忽略后一个: {Name}", device.Name);
        }

        _logger.LogInformation("Modbus 客户端池初始化完成，共 {Count} 台设备", _clients.Count);
    }

    public ModbusTcpClient? GetClient(string deviceName)
        => _clients.TryGetValue(deviceName, out var client) ? client : null;

    public IReadOnlyList<string> DeviceNames => _clients.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients.Values)
        {
            await client.DisposeAsync().ConfigureAwait(false);
        }
        _clients.Clear();
    }
}
