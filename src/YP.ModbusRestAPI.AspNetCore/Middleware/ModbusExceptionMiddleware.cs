using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using YP.ModbusRestAPI.AspNetCore.Models;
using YP.ModbusRestAPI.Core.Protocol;

namespace YP.ModbusRestAPI.AspNetCore.Middleware;

/// <summary>
/// 全局异常中间件：把 Modbus 协议异常映射为 502，其它未处理异常映射为 500，
/// 并保持统一响应结构。
/// </summary>
public sealed class ModbusExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ModbusExceptionMiddleware> _logger;

    public ModbusExceptionMiddleware(RequestDelegate next, ILogger<ModbusExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (ModbusException ex)
        {
            _logger.LogWarning(ex, "Modbus 协议异常: {Path}", context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status502BadGateway;
                await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail(ex.Message));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "未处理的异常: {Path}", context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail($"服务器内部错误: {ex.Message}"));
            }
        }
    }
}
