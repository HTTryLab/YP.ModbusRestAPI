using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace YP.ModbusRestAPI.Demo;

/// <summary>
/// 内置模拟 Modbus TCP 从站，仅供 demo 使用。提供带真实意义的演示数据，
/// 支持功能码 01/02/03/04/05/06/0F/10，写操作会更新内部寄存器以便验证回读。
/// </summary>
public sealed class DemoModbusSlave : IHostedService, IAsyncDisposable
{
    private readonly int _port;
    private readonly int _responseDelayMs;
    private readonly ILogger<DemoModbusSlave> _logger;
    private readonly ushort[] _registers = new ushort[64];
    private readonly bool[] _coils = new bool[32];
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    public DemoModbusSlave(int port, ILogger<DemoModbusSlave> logger)
    {
        _port = port;
        _logger = logger;
        // 演示排队超时用：设置 DEMO_SLAVE_DELAY_MS 可让从站延迟响应，默认 0。
        string? delay = Environment.GetEnvironmentVariable("DEMO_SLAVE_DELAY_MS");
        _responseDelayMs = int.TryParse(delay, out int ms) && ms > 0 ? ms : 0;
        InitializeDemoData();
    }

    /// <summary>初始化演示数据：温度 23.6℃、压力 101.3kPa、功率原始值 1250、字符串 PUMP-01 等。</summary>
    private void InitializeDemoData()
    {
        WriteFloat32(0, 23.6f);          // 寄存器 0-1：温度
        WriteFloat32(2, 101.3f);         // 寄存器 2-3：压力
        _registers[4] = 0;               // 寄存器 4：故障码
        _registers[5] = 0x0008;          // 寄存器 5：bit3 = true（泵使能）
        _registers[6] = 0;               // 寄存器 6-7：Int32 1250（配合 Scale 0.1 → 125.0 kW）
        _registers[7] = 1250;
        _registers[8] = 0;               // 计数器
        _registers[9] = 0;

        byte[] text = Encoding.ASCII.GetBytes("PUMP-01");
        for (int i = 0; i < text.Length; i += 2)
        {
            ushort word = (ushort)(text[i] << 8);
            if (i + 1 < text.Length) word |= text[i + 1];
            _registers[10 + i / 2] = word;
        }

        // 寄存器 20-21：值 50.5 按 DCBA 布局存储（字序+字节序均反转），
        // 用于验证点位配置 ByteOrder=CDAB + SwapHighLow=true 能正确解析。
        _registers[20] = 0x0000;
        _registers[21] = 0x4A42;

        // 寄存器 22~28：高低位转换演示数据
        _registers[22] = 0x1234;         // BCD 码：十进制 1234
        _registers[23] = 0x0004;         // 格雷码：对应二进制 7
        _registers[24] = 0x1234;         // 高字节 0x12=18，低字节 0x34=52
        _registers[25] = 0xABC5;         // bit4~7 = 0xC = 12
        _registers[26] = 0x0001;         // 位反转后 0x8000 = 32768
        _registers[27] = 0x1234;         // 半字节交换后 0x2143 = 8515
        _registers[28] = 25;             // 偏移标定：25 + 40 = 65

        _coils[0] = true;                // 电机运行
        _coils[1] = false;               // 阀门开
        _coils[2] = true;                // 常闭故障信号，取反后对外为 false
    }

    private void WriteFloat32(int index, float value)
    {
        uint bits = BitConverter.ToUInt32(BitConverter.GetBytes(value), 0);
        _registers[index] = (ushort)(bits >> 16);
        _registers[index + 1] = (ushort)bits;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _listener = new TcpListener(IPAddress.Loopback, _port);
        _listener.Start();
        _acceptLoop = AcceptLoopAsync(_cts.Token);
        _logger.LogInformation("模拟 Modbus 从站已启动，监听 127.0.0.1:{Port}", _port);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        _listener?.Stop();
        if (_acceptLoop is not null)
        {
            try { await _acceptLoop; }
            catch (OperationCanceledException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _cts?.Dispose();
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client = await _listener!.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            await using var stream = client.GetStream();
            var header = new byte[7];
            while (!ct.IsCancellationRequested)
            {
                if (!await TryReadExactlyAsync(stream, header, ct)) break;
                ushort tid = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
                ushort length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2));
                byte unit = header[6];
                if (length < 2 || length > 254) break;

                var request = new byte[length - 1];
                if (!await TryReadExactlyAsync(stream, request, ct)) break;

                byte[] response = Process(request);
                if (_responseDelayMs > 0)
                    await Task.Delay(_responseDelayMs, ct);
                await stream.WriteAsync(BuildFrame(tid, unit, response), ct);
            }
        }
    }

    private byte[] Process(byte[] request)
    {
        byte fc = request[0];
        ushort address = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(1, 2));
        ushort quantity = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3, 2));

        switch (fc)
        {
            case 0x01:
            case 0x02:
            {
                if (address + quantity > _coils.Length) return ExceptionResponse(fc, 0x02);
                int byteCount = (quantity + 7) / 8;
                var response = new byte[2 + byteCount];
                response[0] = fc;
                response[1] = (byte)byteCount;
                for (int i = 0; i < quantity; i++)
                    if (_coils[address + i]) response[2 + i / 8] |= (byte)(1 << (i % 8));
                return response;
            }
            case 0x03:
            case 0x04:
            {
                if (address + quantity > _registers.Length) return ExceptionResponse(fc, 0x02);
                var response = new byte[2 + quantity * 2];
                response[0] = fc;
                response[1] = (byte)(quantity * 2);
                for (int i = 0; i < quantity; i++)
                    BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(2 + i * 2, 2), _registers[address + i]);
                return response;
            }
            case 0x05:
            {
                bool value = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3, 2)) == 0xFF00;
                if (address >= _coils.Length) return ExceptionResponse(fc, 0x02);
                _coils[address] = value;
                return request; // 写单线圈响应回显请求
            }
            case 0x06:
            {
                ushort value = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3, 2));
                if (address >= _registers.Length) return ExceptionResponse(fc, 0x02);
                _registers[address] = value;
                return request; // 写单寄存器响应回显请求
            }
            case 0x0F:
            {
                if (address + quantity > _coils.Length) return ExceptionResponse(fc, 0x02);
                for (int i = 0; i < quantity; i++)
                    _coils[address + i] = (request[6 + i / 8] & (1 << (i % 8))) != 0;
                return request[..5]; // 回显地址和数量
            }
            case 0x10:
            {
                if (address + quantity > _registers.Length) return ExceptionResponse(fc, 0x02);
                for (int i = 0; i < quantity; i++)
                    _registers[address + i] = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(6 + i * 2, 2));
                return request[..5]; // 回显地址和数量
            }
            default:
                return ExceptionResponse(fc, 0x01);
        }
    }

    private static byte[] ExceptionResponse(byte fc, byte code) => new[] { (byte)(fc | 0x80), code };

    private static byte[] BuildFrame(ushort tid, byte unit, byte[] pdu)
    {
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), tid);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(1 + pdu.Length));
        frame[6] = unit;
        pdu.CopyTo(frame, 7);
        return frame;
    }

    private static async Task<bool> TryReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset), ct);
            if (read == 0) return false;
            offset += read;
        }
        return true;
    }
}
