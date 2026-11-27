using YP.ModbusRestAPI.AspNetCore.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

// 一行注册：从 appsettings.json 的 "Modbus" 节点加载设备与点位配置
builder.Services.AddModbusRestApi(builder.Configuration);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "Modbus TCP to REST API",
        Version = "v1",
        Description = "通过 REST 接口读写 Modbus TCP 设备的点位数据"
    });
});

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// 一行接入：注册异常中间件并映射全部 REST 端点
app.UseModbusRestApi();

app.Run();
