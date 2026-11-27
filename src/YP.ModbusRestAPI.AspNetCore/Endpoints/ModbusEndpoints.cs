using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using YP.ModbusRestAPI.AspNetCore.Models;
using YP.ModbusRestAPI.Core.Protocol;
using YP.ModbusRestAPI.Core.Services;

namespace YP.ModbusRestAPI.AspNetCore.Endpoints;

/// <summary>
/// Modbus REST API 的 Minimal API 端点集合。
/// 默认路由前缀 /api/modbus，可通过 MapModbusRestApi(prefix) 修改。
/// </summary>
public static class ModbusEndpoints
{
    public static RouteGroupBuilder MapModbusApi(this IEndpointRouteBuilder endpoints, string prefix = "/api/modbus")
    {
        var group = endpoints.MapGroup(prefix).WithTags("Modbus");

        group.MapGet("/health", () => Results.Ok(new { status = "ok", timestamp = DateTimeOffset.UtcNow }))
            .WithName("Modbus_Health").WithSummary("服务健康检查");

        group.MapGet("/devices", (IModbusPointService service) =>
            {
                var devices = service.Devices.Select(d => new DeviceDto(
                    d.Name, d.Host, d.Port, d.UnitId, d.Enabled, d.Points.Count));
                return Results.Ok(ApiResponse<IEnumerable<DeviceDto>>.Ok(devices));
            })
            .WithName("Modbus_ListDevices").WithSummary("列出所有已配置的设备");

        group.MapGet("/status", (IModbusPointService service) =>
                Results.Ok(ApiResponse<IReadOnlyList<DeviceStatus>>.Ok(service.GetDevicesStatus())))
            .WithName("Modbus_DeviceStatus").WithSummary("查询所有设备连接状态");

        group.MapGet("/{device}/points", (string device, IModbusPointService service) =>
            {
                var dev = service.GetDevice(device);
                if (dev is null)
                    return Results.NotFound(ApiResponse<IEnumerable<PointDto>>.Fail($"设备 '{device}' 不存在"));

                var points = dev.Points.Select(p => new PointDto(
                    p.Name, p.Description, p.FunctionCode.ToString(), p.DataType.ToString(),
                    p.ByteOrder.ToString(), p.SwapHighLow, p.Address, p.RegisterCount, p.BitIndex,
                    p.Scale, p.Unit, p.Writable, p.Transform));
                return Results.Ok(ApiResponse<IEnumerable<PointDto>>.Ok(points));
            })
            .WithName("Modbus_ListPoints").WithSummary("列出设备的点位定义");

        group.MapGet("/{device}/points/{point}", async (string device, string point,
                IModbusPointService service, CancellationToken ct) =>
            {
                var result = await service.ReadAsync(device, point, ct);
                return result.Success
                    ? Results.Ok(ApiResponse<PointReadResult>.Ok(result))
                    : Results.Ok(ApiResponse<PointReadResult>.Fail(result.Error ?? "读取失败"));
            })
            .WithName("Modbus_ReadPoint").WithSummary("读取单个点位");

        group.MapGet("/{device}/read/all", async (string device, IModbusPointService service, CancellationToken ct) =>
            {
                var results = await service.ReadAllAsync(device, ct);
                return Results.Ok(ApiResponse<IReadOnlyList<PointReadResult>>.Ok(results));
            })
            .WithName("Modbus_ReadAll").WithSummary("读取设备全部点位");

        group.MapPost("/{device}/read", async (string device, BatchReadRequest? request,
                IModbusPointService service, CancellationToken ct) =>
            {
                if (request?.Points is null || request.Points.Count == 0)
                    return Results.BadRequest(ApiResponse<IReadOnlyList<PointReadResult>>.Fail("请求体 points 不能为空"));

                var results = await service.ReadPointsAsync(device, request.Points, ct);
                return Results.Ok(ApiResponse<IReadOnlyList<PointReadResult>>.Ok(results));
            })
            .WithName("Modbus_BatchRead").WithSummary("批量读取多个点位");

        group.MapPost("/{device}/write/{point}", async (string device, string point,
                WritePointRequest? request, IModbusPointService service, CancellationToken ct) =>
            {
                if (request is null)
                    return Results.BadRequest(ApiResponse<PointWriteResult>.Fail("请求体不能为空"));

                var result = await service.WriteAsync(device, point, Normalize(request.Value), ct);
                return result.Success
                    ? Results.Ok(ApiResponse<PointWriteResult>.Ok(result))
                    : Results.Ok(ApiResponse<PointWriteResult>.Fail(result.Error ?? "写入失败"));
            })
            .WithName("Modbus_WritePoint").WithSummary("写入单个点位");

        group.MapPost("/{device}/write", async (string device, BatchWriteRequest? request,
                IModbusPointService service, CancellationToken ct) =>
            {
                if (request?.Values is null || request.Values.Count == 0)
                    return Results.BadRequest(ApiResponse<IReadOnlyList<PointWriteResult>>.Fail("请求体 values 不能为空"));

                var results = new List<PointWriteResult>(request.Values.Count);
                foreach (var pair in request.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    results.Add(await service.WriteAsync(device, pair.Key, Normalize(pair.Value), ct));
                }
                return Results.Ok(ApiResponse<IReadOnlyList<PointWriteResult>>.Ok(results));
            })
            .WithName("Modbus_BatchWrite").WithSummary("批量写入多个点位");

        // ---------- 高级：直接读写寄存器（绕过点位映射） ----------

        group.MapGet("/{device}/registers", async (string device, IModbusClientPool pool,
                CancellationToken ct, int address, int count, int functionCode = 3) =>
            {
                var client = pool.GetClient(device);
                if (client is null)
                    return Results.NotFound(ApiResponse<ushort[]>.Fail($"设备 '{device}' 不存在或未启用"));
                if (address is < 0 or > 65535 || count is < 1 or > 125)
                    return Results.BadRequest(ApiResponse<ushort[]>.Fail("address 须在 0~65535，count 须在 1~125"));
                if (functionCode is not (3 or 4))
                    return Results.BadRequest(ApiResponse<ushort[]>.Fail("functionCode 仅支持 3（保持寄存器）或 4（输入寄存器）"));

                try
                {
                    var values = functionCode == 3
                        ? await client.ReadHoldingRegistersAsync((ushort)address, (ushort)count, ct)
                        : await client.ReadInputRegistersAsync((ushort)address, (ushort)count, ct);
                    return Results.Ok(ApiResponse<ushort[]>.Ok(values));
                }
                catch (Exception ex)
                {
                    return Results.Ok(ApiResponse<ushort[]>.Fail(ex.Message));
                }
            })
            .WithName("Modbus_ReadRegisters").WithSummary("直接读取原始寄存器");

        group.MapPost("/{device}/registers", async (string device, RegisterWriteRequest? request,
                IModbusClientPool pool, CancellationToken ct) =>
            {
                var client = pool.GetClient(device);
                if (client is null)
                    return Results.NotFound(ApiResponse<PointWriteResult>.Fail($"设备 '{device}' 不存在或未启用"));
                if (request is null || request.Address is < 0 or > 65535)
                    return Results.BadRequest(ApiResponse<PointWriteResult>.Fail("非法 address"));
                if (request.Values is null || request.Values.Count is < 1 or > 123 || request.Values.Any(v => v is < 0 or > 65535))
                    return Results.BadRequest(ApiResponse<PointWriteResult>.Fail("values 数量须在 1~123，每项须在 0~65535"));

                try
                {
                    var values = request.Values.Select(v => (ushort)v).ToArray();
                    if (values.Length == 1)
                        await client.WriteSingleRegisterAsync((ushort)request.Address, values[0], ct);
                    else
                        await client.WriteMultipleRegistersAsync((ushort)request.Address, values, ct);
                    return Results.Ok(ApiResponse<PointWriteResult>.Ok(new PointWriteResult(device, "registers", true, null, DateTimeOffset.UtcNow)));
                }
                catch (Exception ex)
                {
                    return Results.Ok(ApiResponse<PointWriteResult>.Fail(ex.Message));
                }
            })
            .WithName("Modbus_WriteRegisters").WithSummary("直接写入原始寄存器");

        return group;
    }

    /// <summary>把 JSON 反序列化产生的 JsonElement 转为普通 CLR 值，便于点位服务统一处理。</summary>
    private static object? Normalize(object? value)
    {
        if (value is not JsonElement element) return value;
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt32(out int i) ? i
                : element.TryGetInt64(out long l) ? l
                : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            _ => element.ToString()
        };
    }

    private sealed record DeviceDto(string Name, string Host, int Port, int UnitId, bool Enabled, int PointCount);

    private sealed record PointDto(
        string Name, string? Description, string FunctionCode, string DataType, string ByteOrder, bool SwapHighLow,
        int Address, int RegisterCount, int BitIndex, double Scale, string? Unit, bool Writable, object? Transform);
}
