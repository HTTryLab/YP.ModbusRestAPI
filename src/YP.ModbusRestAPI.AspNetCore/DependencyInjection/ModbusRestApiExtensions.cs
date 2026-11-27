using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YP.ModbusRestAPI.AspNetCore.Endpoints;
using YP.ModbusRestAPI.AspNetCore.Middleware;
using YP.ModbusRestAPI.Core.Configuration;
using YP.ModbusRestAPI.Core.DependencyInjection;

namespace YP.ModbusRestAPI.AspNetCore.DependencyInjection;

/// <summary>
/// ASP.NET Core 一行接入扩展。其它项目只需：
/// <code>
/// builder.Services.AddModbusRestApi(builder.Configuration);
/// ...
/// app.UseModbusRestApi();
/// </code>
/// </summary>
public static class ModbusRestApiExtensions
{
    public static IServiceCollection AddModbusRestApi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModbusCore(configuration);
        return services;
    }

    public static IServiceCollection AddModbusRestApi(this IServiceCollection services, Action<ModbusOptions> configure)
    {
        services.AddModbusCore(configure);
        return services;
    }

    /// <summary>仅映射端点，不注册异常中间件（适合宿主已有全局异常处理的情况）。</summary>
    public static IEndpointRouteBuilder MapModbusRestApi(this IEndpointRouteBuilder endpoints, string prefix = "/api/modbus")
        => endpoints.MapModbusApi(prefix);

    /// <summary>注册异常中间件并映射全部端点，推荐的一行接入方式。</summary>
    public static WebApplication UseModbusRestApi(this WebApplication app, string prefix = "/api/modbus")
    {
        app.UseMiddleware<ModbusExceptionMiddleware>();
        app.MapModbusApi(prefix);
        return app;
    }
}
