using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using YP.ModbusRestAPI.Core.Protocol;
using Xunit;

namespace YP.ModbusRestAPI.Tests;

/// <summary>用本地模拟从站验证 MBAP 帧封装、事务 ID 匹配与异常码解析。</summary>
public class ModbusTcpClientTests
{
    [Fact]
    public async Task ReadHoldingRegisters_ShouldBuildMbapFrameAndParseResponse()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var serverClient = await listener.AcceptTcpClientAsync();
            using var stream = serverClient.GetStream();

            var header = new byte[7];
            await ReadExactlyAsync(stream, header);
            ushort tid = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2, 2))); // ProtocolId = 0
            Assert.Equal(1, header[6]);                                                // UnitId
            Assert.Equal(6, BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2))); // 1 + PDU(5)

            var request = new byte[5];
            await ReadExactlyAsync(stream, request);
            Assert.Equal(0x03, request[0]);
            Assert.Equal(0, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(1, 2)));
            Assert.Equal(2, BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(3, 2)));

            byte[] responsePdu = { 0x03, 0x04, 0x12, 0x34, 0x56, 0x78 };
            byte[] frame = BuildServerFrame(tid, responsePdu);
            await stream.WriteAsync(frame);
        });

        await using var client = new ModbusTcpClient("127.0.0.1", port, 1, 2000, 0, 0);
        var registers = await client.ReadHoldingRegistersAsync(0, 2);

        Assert.Equal(new ushort[] { 0x1234, 0x5678 }, registers);
        await serverTask;
        listener.Stop();
    }

    [Fact]
    public async Task ExceptionResponse_ShouldThrowModbusExceptionWithCode()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverTask = Task.Run(async () =>
        {
            using var serverClient = await listener.AcceptTcpClientAsync();
            using var stream = serverClient.GetStream();

            var header = new byte[7];
            await ReadExactlyAsync(stream, header);
            ushort tid = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
            var request = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2)) - 1];
            await ReadExactlyAsync(stream, request);

            byte[] responsePdu = { 0x83, 0x02 }; // 非法数据地址
            await stream.WriteAsync(BuildServerFrame(tid, responsePdu));
        });

        await using var client = new ModbusTcpClient("127.0.0.1", port, 1, 2000, 0, 0);
        var ex = await Assert.ThrowsAsync<ModbusException>(() => client.ReadHoldingRegistersAsync(999, 1));

        Assert.Equal(ModbusExceptionCode.IllegalDataAddress, ex.Code);
        Assert.Equal(ModbusFunctionCode.ReadHoldingRegisters, ex.FunctionCode);
        await serverTask;
        listener.Stop();
    }

    private static byte[] BuildServerFrame(ushort tid, byte[] pdu)
    {
        var frame = new byte[7 + pdu.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), tid);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(2, 2), 0);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(1 + pdu.Length));
        frame[6] = 1;
        pdu.CopyTo(frame, 7);
        return frame;
    }

    private static async Task ReadExactlyAsync(NetworkStream stream, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(offset, buffer.Length - offset));
            if (read == 0) throw new IOException("模拟从站连接被关闭");
            offset += read;
        }
    }
}
