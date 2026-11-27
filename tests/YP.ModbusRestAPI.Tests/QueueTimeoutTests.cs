using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using YP.ModbusRestAPI.Core.Protocol;
using Xunit;

namespace YP.ModbusRestAPI.Tests;

/// <summary>验证请求排队超时：慢设备场景下后续请求快速失败，而不是无限堆积。</summary>
public class QueueTimeoutTests
{
    [Fact]
    public async Task QueuedRequests_ShouldFailFast_WhenWaitExceedsLimit()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        // 模拟从站：只处理第一个请求，并故意延迟 400ms 占住请求闸门
        var serverTask = Task.Run(async () =>
        {
            using var serverClient = await listener.AcceptTcpClientAsync();
            using var stream = serverClient.GetStream();

            var header = new byte[7];
            await ReadExactlyAsync(stream, header);
            ushort tid = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(0, 2));
            var pdu = new byte[BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4, 2)) - 1];
            await ReadExactlyAsync(stream, pdu);

            await Task.Delay(400);

            byte[] responsePdu = { 0x03, 0x02, 0x12, 0x34 };
            var frame = new byte[7 + responsePdu.Length];
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(0, 2), tid);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), (ushort)(1 + responsePdu.Length));
            frame[6] = 1;
            responsePdu.CopyTo(frame, 7);
            await stream.WriteAsync(frame);
        });

        // 排队等待上限 100ms，远小于从站处理时间
        await using var client = new ModbusTcpClient("127.0.0.1", port, 1, 3000, 0, 0, null, 100);
        var tasks = Enumerable.Range(0, 3)
            .Select(_ => client.ReadHoldingRegistersAsync(0, 1))
            .ToArray();

        var outcomes = await Task.WhenAll(tasks.Select(async t =>
        {
            try
            {
                await t;
                return "ok";
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }));

        Assert.Equal("ok", outcomes[0]);
        Assert.Contains("排队超时", outcomes[1]);
        Assert.Contains("排队超时", outcomes[2]);
        Assert.Contains("100ms", outcomes[1]);

        await serverTask;
        listener.Stop();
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
