using System.Buffers.Binary;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace YP.ModbusRestAPI.Core.Protocol;

/// <summary>
/// 自研 Modbus TCP 客户端。封装 MBAP 帧、事务 ID 匹配、超时重试与断线重连。
/// 单个实例内部以信号量串行化请求，保证同一 TCP 连接上的事务不会交错。
/// </summary>
public sealed class ModbusTcpClient : IAsyncDisposable
{
    private const int MaxPduLength = 253;

    private readonly string _host;
    private readonly int _port;
    private readonly byte _unitId;
    private readonly int _timeoutMs;
    private readonly int _retries;
    private readonly int _retryDelayMs;
    private readonly int _queueTimeoutMs;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _requestGate = new(1, 1);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly object _sync = new();

    private TcpClient? _tcpClient;
    private NetworkStream? _stream;
    private ushort _transactionId;
    private bool _disposed;

    /// <summary>当前 TCP 连接是否可用。</summary>
    public bool IsConnected { get; private set; }

    /// <summary>设备地址，格式为 host:port。</summary>
    public string Endpoint => $"{_host}:{_port}";

    /// <summary>最近一次错误信息。</summary>
    public string? LastError { get; private set; }

    /// <summary>最近一次成功通信时间。</summary>
    public DateTimeOffset? LastSuccessAt { get; private set; }

    public ModbusTcpClient(
        string host,
        int port = 502,
        byte unitId = 1,
        int timeoutMs = 3000,
        int retries = 2,
        int retryDelayMs = 100,
        ILogger? logger = null,
        int queueTimeoutMs = 5000)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("主机地址不能为空", nameof(host));
        if (port is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (timeoutMs < 100) throw new ArgumentOutOfRangeException(nameof(timeoutMs), "超时不得小于 100ms");
        if (retries < 0) throw new ArgumentOutOfRangeException(nameof(retries));

        _host = host;
        _port = port;
        _unitId = unitId;
        _timeoutMs = timeoutMs;
        _retries = retries;
        _retryDelayMs = Math.Max(0, retryDelayMs);
        _queueTimeoutMs = Math.Max(0, queueTimeoutMs);
        _logger = logger ?? NullLogger.Instance;
    }

    // ---------- 读操作 ----------

    /// <summary>读线圈（0x01），返回按地址从低到高排列的位数组。</summary>
    public Task<bool[]> ReadCoilsAsync(ushort address, ushort quantity, CancellationToken ct = default)
        => ReadBitsAsync(ModbusFunctionCode.ReadCoils, address, quantity, 2000, ct);

    /// <summary>读离散输入（0x02）。</summary>
    public Task<bool[]> ReadDiscreteInputsAsync(ushort address, ushort quantity, CancellationToken ct = default)
        => ReadBitsAsync(ModbusFunctionCode.ReadDiscreteInputs, address, quantity, 2000, ct);

    /// <summary>读保持寄存器（0x03）。</summary>
    public Task<ushort[]> ReadHoldingRegistersAsync(ushort address, ushort quantity, CancellationToken ct = default)
        => ReadRegistersAsync(ModbusFunctionCode.ReadHoldingRegisters, address, quantity, ct);

    /// <summary>读输入寄存器（0x04）。</summary>
    public Task<ushort[]> ReadInputRegistersAsync(ushort address, ushort quantity, CancellationToken ct = default)
        => ReadRegistersAsync(ModbusFunctionCode.ReadInputRegisters, address, quantity, ct);

    // ---------- 写操作 ----------

    /// <summary>写单个线圈（0x05）。</summary>
    public async Task WriteSingleCoilAsync(ushort address, bool value, CancellationToken ct = default)
    {
        var pdu = new byte[5];
        pdu[0] = (byte)ModbusFunctionCode.WriteSingleCoil;
        WriteU16(pdu, 1, address);
        WriteU16(pdu, 3, value ? (ushort)0xFF00 : (ushort)0x0000);
        await SendAsync(pdu, ModbusFunctionCode.WriteSingleCoil, ct).ConfigureAwait(false);
    }

    /// <summary>写单个保持寄存器（0x06）。</summary>
    public async Task WriteSingleRegisterAsync(ushort address, ushort value, CancellationToken ct = default)
    {
        var pdu = new byte[5];
        pdu[0] = (byte)ModbusFunctionCode.WriteSingleRegister;
        WriteU16(pdu, 1, address);
        WriteU16(pdu, 3, value);
        await SendAsync(pdu, ModbusFunctionCode.WriteSingleRegister, ct).ConfigureAwait(false);
    }

    /// <summary>写多个线圈（0x0F）。</summary>
    public async Task WriteMultipleCoilsAsync(ushort address, bool[] values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ValidateQuantity(values.Length, 1, 1968);

        int byteCount = (values.Length + 7) / 8;
        var pdu = new byte[6 + byteCount];
        pdu[0] = (byte)ModbusFunctionCode.WriteMultipleCoils;
        WriteU16(pdu, 1, address);
        WriteU16(pdu, 3, (ushort)values.Length);
        pdu[5] = (byte)byteCount;
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i]) pdu[6 + i / 8] |= (byte)(1 << (i % 8));
        }

        await SendAsync(pdu, ModbusFunctionCode.WriteMultipleCoils, ct).ConfigureAwait(false);
    }

    /// <summary>写多个保持寄存器（0x10）。</summary>
    public async Task WriteMultipleRegistersAsync(ushort address, ushort[] values, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        ValidateQuantity(values.Length, 1, 123);

        var pdu = new byte[6 + values.Length * 2];
        pdu[0] = (byte)ModbusFunctionCode.WriteMultipleRegisters;
        WriteU16(pdu, 1, address);
        WriteU16(pdu, 3, (ushort)values.Length);
        pdu[5] = (byte)(values.Length * 2);
        for (int i = 0; i < values.Length; i++)
        {
            WriteU16(pdu, 6 + i * 2, values[i]);
        }

        await SendAsync(pdu, ModbusFunctionCode.WriteMultipleRegisters, ct).ConfigureAwait(false);
    }

    // ---------- 内部实现 ----------

    private async Task<bool[]> ReadBitsAsync(ModbusFunctionCode fc, ushort address, ushort quantity, int max, CancellationToken ct)
    {
        ValidateQuantity(quantity, 1, max);
        var pdu = new byte[5];
        pdu[0] = (byte)fc;
        WriteU16(pdu, 1, address);
        WriteU16(pdu, 3, quantity);

        var response = await SendAsync(pdu, fc, ct).ConfigureAwait(false);
        if (response.Length < 2) throw new ModbusException(ModbusExceptionCode.ServerFailure, "读位响应过短", fc);

        int byteCount = response[1];
        if (response.Length < 2 + byteCount) throw new ModbusException(ModbusExceptionCode.ServerFailure, "读位响应字节数不匹配", fc);

        var result = new bool[quantity];
        for (int i = 0; i < quantity; i++)
        {
            result[i] = (response[2 + i / 8] & (1 << (i % 8))) != 0;
        }
        return result;
    }

    private async Task<ushort[]> ReadRegistersAsync(ModbusFunctionCode fc, ushort address, ushort quantity, CancellationToken ct)
    {
        ValidateQuantity(quantity, 1, 125);
        var pdu = new byte[5];
        pdu[0] = (byte)fc;
        WriteU16(pdu, 1, address);
        WriteU16(pdu, 3, quantity);

        var response = await SendAsync(pdu, fc, ct).ConfigureAwait(false);
        if (response.Length < 2) throw new ModbusException(ModbusExceptionCode.ServerFailure, "读寄存器响应过短", fc);

        int byteCount = response[1];
        if (byteCount != quantity * 2) throw new ModbusException(ModbusExceptionCode.ServerFailure, "读寄存器响应字节数不匹配", fc);
        if (response.Length < 2 + byteCount) throw new ModbusException(ModbusExceptionCode.ServerFailure, "读寄存器响应被截断", fc);

        var result = new ushort[quantity];
        for (int i = 0; i < quantity; i++)
        {
            result[i] = BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(2 + i * 2, 2));
        }
        return result;
    }

    /// <summary>发送请求并返回 PDU（含功能码），自动处理事务 ID、重试和异常响应。</summary>
    private async Task<byte[]> SendAsync(byte[] pdu, ModbusFunctionCode expectedFc, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool entered = await TryEnterRequestGateAsync(ct).ConfigureAwait(false);
        if (!entered)
            throw new ModbusException(ModbusExceptionCode.ServerBusy,
                $"设备 {Endpoint} 请求排队超时（{_queueTimeoutMs}ms），当前并发请求过多");
        try
        {
            Exception? lastError = null;
            for (int attempt = 0; attempt <= _retries; attempt++)
            {
                try
                {
                    await EnsureConnectedAsync(ct).ConfigureAwait(false);

                    ushort tid = NextTransactionId();
                    byte[] frame = BuildFrame(tid, pdu);
                    await WriteFrameAsync(frame, ct).ConfigureAwait(false);
                    byte[] response = await ReadFrameAsync(tid, ct).ConfigureAwait(false);

                    ValidateResponse(response, expectedFc);
                    LastError = null;
                    LastSuccessAt = DateTimeOffset.UtcNow;
                    return response;
                }
                catch (ModbusException)
                {
                    // 协议层异常（非法地址/值等）是确定性错误，重试没有意义。
                    throw;
                }
                catch (Exception ex) when (ex is IOException or SocketException or TimeoutException or OperationCanceledException)
                {
                    lastError = ex;
                    DropConnection();
                    if (ct.IsCancellationRequested) throw;
                    if (attempt == _retries) break;
                    if (_retryDelayMs > 0)
                        await Task.Delay(_retryDelayMs, ct).ConfigureAwait(false);
                    _logger.LogWarning(ex, "Modbus 请求失败，第 {Attempt}/{Retries} 次重试，设备 {Endpoint}", attempt + 1, _retries, Endpoint);
                }
            }

            LastError = lastError?.Message ?? "未知通信错误";
            throw new IOException($"与 Modbus 设备 {Endpoint} 通信失败（已重试 {_retries} 次）: {LastError}", lastError);
        }
        finally
        {
            _requestGate.Release();
        }
    }

    /// <summary>
    /// 获取请求闸门。返回 false 表示排队超时；调用方主动取消则原样抛出。
    /// </summary>
    private async Task<bool> TryEnterRequestGateAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_queueTimeoutMs <= 0)
        {
            await _requestGate.WaitAsync(ct).ConfigureAwait(false);
            return true;
        }

        try
        {
            return await _requestGate.WaitAsync(_queueTimeoutMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
    }

    private async Task EnsureConnectedAsync(CancellationToken ct)
    {
        if (IsConnected && _tcpClient?.Connected == true) return;

        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (IsConnected && _tcpClient?.Connected == true) return;

            DropConnection();
            var client = new TcpClient { NoDelay = true };
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(_timeoutMs);
                await client.ConnectAsync(_host, _port, timeoutCts.Token).ConfigureAwait(false);
                client.ReceiveTimeout = _timeoutMs;
                client.SendTimeout = _timeoutMs;

                lock (_sync)
                {
                    _tcpClient = client;
                    _stream = client.GetStream();
                    IsConnected = true;
                }
                _logger.LogInformation("已连接 Modbus TCP 设备 {Endpoint} (UnitId={UnitId})", Endpoint, _unitId);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private byte[] BuildFrame(ushort transactionId, byte[] pdu)
    {
        if (pdu.Length > MaxPduLength) throw new ModbusException(ModbusExceptionCode.IllegalDataValue, "PDU 超过 253 字节");

        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), transactionId);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), 0);                     // Protocol ID = 0
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(1 + pdu.Length)); // Length = UnitId + PDU
        frame[6] = _unitId;
        pdu.CopyTo(frame, 7);
        return frame;
    }

    private async Task WriteFrameAsync(byte[] frame, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeoutMs);
        NetworkStream stream = _stream ?? throw new IOException("连接未建立");

        try
        {
            await stream.WriteAsync(frame, timeoutCts.Token).ConfigureAwait(false);
            await stream.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"写入 {Endpoint} 超时（{_timeoutMs}ms）");
        }
    }

    private async Task<byte[]> ReadFrameAsync(ushort expectedTid, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeoutMs);

        var header = new byte[7];
        try
        {
            await ReadExactlyAsync(header, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"读取 {Endpoint} 响应头超时（{_timeoutMs}ms）");
        }

        ushort tid = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
        ushort protocolId = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2));
        ushort length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
        byte unitId = header[6];

        if (protocolId != 0) throw new IOException($"非法协议标识 {protocolId}");
        if (tid != expectedTid) throw new IOException($"事务 ID 不匹配: 期望 {expectedTid}, 实际 {tid}");
        if (unitId != _unitId) throw new IOException($"单元 ID 不匹配: 期望 {_unitId}, 实际 {unitId}");
        if (length < 2 || length > 1 + MaxPduLength) throw new IOException($"非法报文长度 {length}");

        var pdu = new byte[length - 1];
        try
        {
            await ReadExactlyAsync(pdu, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"读取 {Endpoint} 响应体超时（{_timeoutMs}ms）");
        }
        return pdu;
    }

    private async Task ReadExactlyAsync(byte[] buffer, CancellationToken ct)
    {
        NetworkStream stream = _stream ?? throw new IOException("连接未建立");
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct).ConfigureAwait(false);
            if (read == 0) throw new IOException($"设备 {Endpoint} 关闭了连接");
            offset += read;
        }
    }

    private static void ValidateResponse(byte[] pdu, ModbusFunctionCode expectedFc)
    {
        if (pdu.Length == 0) throw new ModbusException(ModbusExceptionCode.ServerFailure, "空响应");

        byte fc = pdu[0];
        if ((fc & 0x80) != 0)
        {
            var code = pdu.Length > 1 ? (ModbusExceptionCode)pdu[1] : ModbusExceptionCode.ServerFailure;
            string message = code switch
            {
                ModbusExceptionCode.IllegalFunction => "从站不支持该功能码",
                ModbusExceptionCode.IllegalDataAddress => "非法数据地址（寄存器/线圈地址超出范围）",
                ModbusExceptionCode.IllegalDataValue => "非法数据值",
                ModbusExceptionCode.ServerFailure => "从站设备故障",
                ModbusExceptionCode.Acknowledge => "从站已确认，处理中",
                ModbusExceptionCode.ServerBusy => "从站忙",
                ModbusExceptionCode.GatewayPathUnavailable => "网关路径不可用",
                ModbusExceptionCode.GatewayTargetNoResponse => "网关目标设备无响应",
                _ => $"未知异常码 0x{(byte)code:X2}"
            };
            throw new ModbusException(code, $"Modbus 异常响应 0x{(byte)code:X2}: {message}", expectedFc);
        }

        if (fc != (byte)expectedFc)
            throw new IOException($"响应功能码不匹配: 期望 0x{(byte)expectedFc:X2}, 实际 0x{fc:X2}");
    }

    private ushort NextTransactionId() => unchecked(++_transactionId);

    private static void WriteU16(byte[] buffer, int offset, ushort value)
        => BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(offset, 2), value);

    private static void ValidateQuantity(int quantity, int min, int max)
    {
        if (quantity < min || quantity > max)
            throw new ArgumentOutOfRangeException(nameof(quantity), $"数量必须在 {min}~{max} 之间，当前为 {quantity}");
    }

    private void DropConnection()
    {
        lock (_sync)
        {
            _stream?.Dispose();
            _tcpClient?.Dispose();
            _stream = null;
            _tcpClient = null;
            IsConnected = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        DropConnection();
        _requestGate.Dispose();
        _connectGate.Dispose();
        GC.SuppressFinalize(this);
        await ValueTask.CompletedTask.ConfigureAwait(false);
    }
}
