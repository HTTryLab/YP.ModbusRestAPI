using YP.ModbusRestAPI.AspNetCore.DependencyInjection;
using YP.ModbusRestAPI.Demo;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddModbusRestApi(builder.Configuration);
builder.Services.AddHostedService(sp =>
    new DemoModbusSlave(1502, sp.GetRequiredService<ILogger<DemoModbusSlave>>()));

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

app.UseSwagger();
app.UseSwaggerUI();
app.UseModbusRestApi();

app.Logger.LogInformation("Demo 已启动，Swagger: /swagger，API 前缀: /api/modbus");
app.Run();
