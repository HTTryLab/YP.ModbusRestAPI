using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using YP.ModbusRestAPI.Core.Configuration;
using YP.ModbusRestAPI.Core.Services;

namespace YP.ModbusRestAPI.Core.DependencyInjection;

/// <summary>
/// 核心层依赖注入扩展。仅注册协议栈和点位服务，不依赖 ASP.NET Core。
/// </summary>
public static class ModbusServiceCollectionExtensions
{
    /// <summary>从 IConfiguration 的 "Modbus" 节点读取设备与点位配置。</summary>
    public static IServiceCollection AddModbusCore(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.Configure<ModbusOptions>(configuration.GetSection(ModbusOptions.SectionName));
        RegisterServices(services);
        return services;
    }

    /// <summary>以代码方式配置设备与点位。</summary>
    public static IServiceCollection AddModbusCore(this IServiceCollection services, Action<ModbusOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);

        services.Configure(configure);
        RegisterServices(services);
        return services;
    }

    private static void RegisterServices(IServiceCollection services)
    {
        services.AddSingleton<IModbusClientPool, ModbusClientPool>();
        services.AddSingleton<IModbusPointService, ModbusPointService>();
    }
}
