# YP.ModbusRestAPI

把 Modbus TCP 设备变成 REST API 的可复用包项目。**协议栈完全自研、零第三方协议依赖**，既可独立部署为网关服务，也可作为 NuGet 包被其它 ASP.NET Core 项目一行接入。

- 目标框架：`net8.0` + `net10.0`（多目标）
- 许可：MIT
- 协议：Modbus TCP（MBAP + PDU），功能码 01 / 02 / 03 / 04 / 05 / 06 / 0F / 10

## 特性

| 能力 | 说明 |
| --- | --- |
| 协议栈自研 | MBAP 帧封装/解析、事务 ID 匹配、长度与单元 ID 校验，无 NModbus 等外部依赖 |
| 连接管理 | 每台设备一个长连接，请求串行化避免事务交错；断线自动重连、超时与重试可配 |
| 批量合并读取 | 相邻地址点位自动合并为一次请求，demo 中 18 个点位压缩到 2 次 Modbus 往返 |
| 排队超时 | 队列等待超限立即返回「设备忙」，避免高并发下请求无限堆积 |
| 点位映射 | 把寄存器地址映射为带名称、类型、单位、缩放系数的业务点位 |
| 数据类型 | Bool / Int16 / UInt16 / Int32 / UInt32 / Int64 / UInt64 / Float32 / Float64 / String |
| 字节序 | ABCD / CDAB / BADC / DCBA 四种字序与字内字节序组合 |
| 高低字交换 | 独立的 `SwapHighLow` 开关，与 ByteOrder 叠加，例如 CDAB + 开关 = DCBA |
| 高低位转换 | 位反转、半字节交换、BCD/格雷码、字节提取、位域提取、布尔取反、加性偏移，均可叠加且读写互逆 |
| 安全写入 | 寄存器位点采用读-改-写，只修改指定 bit，不覆盖同寄存器其它位 |
| 一行接入 | `AddModbusRestApi` + `UseModbusRestApi` 即可在宿主项目暴露完整 REST 接口 |
| 统一响应 | 业务失败也返回 HTTP 200 + `success:false`，调用方只需判断一个字段 |

## 项目结构

```
YP.ModbusRestAPI/
├── src/
│   ├── YP.ModbusRestAPI.Core/         # 核心库（NuGet 包）：协议栈 + 点位服务 + DI
│   │   ├── Protocol/                  #   MBAP/PDU、功能码、异常码、TCP 客户端
│   │   ├── Configuration/             #   设备/点位配置模型
│   │   ├── DataTypes/                 #   数据类型与字节序转换
│   │   ├── Services/                  #   连接池 + 点位读写服务
│   │   └── DependencyInjection/
│   ├── YP.ModbusRestAPI.AspNetCore/   # ASP.NET Core 扩展包：端点 + 中间件 + 一行接入
│   └── YP.ModbusRestAPI.Host/         # 独立可运行网关服务（含 Swagger）
└── tests/
    └── YP.ModbusRestAPI.Tests/        # 协议帧、字节序、数据类型单元测试
```

## 快速开始

### 方式一：独立运行

```bash
cd src/YP.ModbusRestAPI.Host
dotnet run
# 开发环境打开 http://localhost:<port>/swagger
```

编辑 `appsettings.json` 的 `Modbus.Devices` 节点即可接入真实设备，无需改代码。

### 方式二：集成到已有 ASP.NET Core 项目

1. 引用包（项目引用或 `dotnet add package YP.ModbusRestAPI.AspNetCore`）
2. 在 `Program.cs` 中加两行：

```csharp
using YP.ModbusRestAPI.AspNetCore.DependencyInjection;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddModbusRestApi(builder.Configuration); // 读取 "Modbus" 配置节
// 或者用代码配置：builder.Services.AddModbusRestApi(o => { ... });

var app = builder.Build();

app.UseModbusRestApi();   // 异常中间件 + 全部端点，默认前缀 /api/modbus
app.Run();
```

如果宿主已有全局异常处理，只想映射端点：

```csharp
app.MapModbusRestApi("/gateway/modbus"); // 自定义前缀
```

不使用 Web 框架、只想用协议栈时，引用 `YP.ModbusRestAPI.Core` 并调用 `AddModbusCore(...)`，然后注入 `IModbusPointService` 或 `IModbusClientPool`。

## 配置说明

```json
{
  "Modbus": {
    "Devices": [
      {
        "Name": "plc1",              // 设备在 REST 路径中的名称
        "Host": "127.0.0.1",
        "Port": 502,
        "UnitId": 1,
        "TimeoutMs": 3000,           // 单次通信超时
        "Retries": 2,                // 网络失败重试次数（协议异常不重试）
        "RetryDelayMs": 100,
        "QueueTimeoutMs": 5000,      // 请求排队等待上限，超时返回"设备忙"；0 表示不限制
        "Enabled": true,
        "Points": [
          {
            "Name": "Temperature",
            "Description": "环境温度",
            "FunctionCode": 3,       // 1/2/3/4
            "Address": 0,            // 0 基地址：40001 -> 0，40002 -> 1
            "DataType": "Float32",
            "ByteOrder": "ABCD",
            "Scale": 1.0,            // 最终值 = 原始值 × Scale
            "Decimals": 2,
            "Unit": "℃",
            "Writable": false
          }
        ]
      }
    ]
  }
}
```

**Bool 点位**：`FunctionCode` 为 1 或 2 时按线圈/离散输入读取（1 位）；为 3 或 4 时从寄存器取位，`BitIndex` 指定位号（0~15 为寄存器 0，16~31 为寄存器 1）。写入寄存器位时自动读-改-写。

## 高低位转换完全指南

高低位转换分两层：**字节序/字序**（`ByteOrder` + `SwapHighLow`）决定寄存器内字节与寄存器之间的排列；**转换管线**（`Transform`）在其之上做位级变换、提取和数值标定。两层可任意叠加，读写严格互逆。

排查数据不对时，先用原始寄存器接口看未转换的值：

```bash
curl "http://localhost:5000/api/modbus/plc1/registers?address=0&count=4&functionCode=3"
```

### 转换项总览

| 层次 | 配置项 | 作用 | 典型场景 |
| --- | --- | --- | --- |
| 字节序/字序 | `ByteOrder` | 四种字节与字的排列组合 | 多字节数值、字符串 |
| | `SwapHighLow` | 叠加寄存器顺序反转 | 设备字序与约定相反 |
| 位级变换 | `BitReverse` | 16 位内 bit 顺序颠倒 | 特殊状态字 |
| | `NibbleSwap` | 字节内高低 4 位互换 | 某些 BCD 设备 |
| 提取 | `ByteIndex` | 取高字节或低字节 | 一个寄存器拆成两个点位 |
| | `BitFieldStart/Length` | 取连续若干位 | 状态字位域 |
| 数值编码 | `Bcd` | 8421 BCD 与二进制互转 | 仪表读数 |
| | `Gray` | 格雷码与二进制互转 | 旋转编码器 |
| 标定/信号 | `Invert` | 布尔取反 | 常开/常闭信号 |
| | `Offset` | 加性偏移 | 零点非零传感器 |

### 一、字节序与字序（ByteOrder / SwapHighLow）

以 32 位值 `0x12345678` 的四个字节 A=12 B=34 C=56 D=78 表示，寄存器数组按标准大端写出：

| ByteOrder | SwapHighLow | 重排后字节流 | 对应寄存器 | 说明 |
| --- | --- | --- | --- | --- |
| `ABCD` | false | `12 34 56 78` | `0x1234, 0x5678` | 标准大端，默认 |
| `CDAB` | false | `34 12 78 56` | `0x3412, 0x7856` | 寄存器内字节交换 |
| `BADC` | false | `56 78 12 34` | `0x5678, 0x1234` | 寄存器顺序交换 |
| `DCBA` | false | `78 56 34 12` | `0x7856, 0x3412` | 字节与寄存器都交换 |
| `ABCD` | true | `56 78 12 34` | `0x5678, 0x1234` | 同 BADC |
| `CDAB` | true | `78 56 34 12` | `0x7856, 0x3412` | 同 DCBA |

`SwapHighLow` 以**异或**方式叠加到 `ByteOrder` 自带的字序上，因此：`ABCD+开关=BADC`、`CDAB+开关=DCBA`、`BADC+开关=ABCD`、`DCBA+开关=CDAB`。

- 对单寄存器类型（Bool / Int16 / UInt16）无影响，因为只有一个寄存器
- 对 String 类型：`CDAB` 会把每两个字符对调，`SwapHighLow` 会把整个字符串按字符对为单位的顺序反转

**字符串实例**：设备字内小端存储，默认读出 `NZ0C000030`，需要 `ZNC0000003`：

```json
{
  "Name": "SerialCode",
  "DataType": "String",
  "RegisterCount": 5,
  "ByteOrder": "CDAB"
}
```

原始寄存器 `[0x4E5A, 0x3043, 0x3030, 0x3030, 0x3330]`：`ABCD` 解出 `NZ|0C|00|00|30`，`CDAB` 解出 `ZN|C0|00|00|03`。String 必须显式指定 `RegisterCount`（每寄存器 2 字符）。

### 二、位级变换（BitReverse / NibbleSwap）

| 配置项 | 变换 | 示例 | 适用类型 |
| --- | --- | --- | --- |
| `BitReverse` | 每个 16 位寄存器内 bit 顺序颠倒（bit0↔bit15） | `0x0001` ↔ `0x8000`；`0x1234` ↔ `0x2C48` | 全部类型，含 Float32/Float64 |
| `NibbleSwap` | 每个字节内高 4 位与低 4 位互换 | `0x12` ↔ `0x21`，故 `0x1234` ↔ `0x2143` | 全部类型 |

两者均为自反变换，可叠加到任意 `ByteOrder`，也可同时使用。它们作用于**字节序重排之后**的数据，组合时读取顺序是「先 NibbleSwap、再 BitReverse」，写入时严格反序还原。

```json
{ "Name": "ReversedStatus", "DataType": "UInt16", "Transform": { "BitReverse": true } }
{ "Name": "NibbleValue", "DataType": "UInt16", "Transform": { "NibbleSwap": true } }
```

### 三、提取类（ByteIndex / BitField）

提取类配置会返回一个**新值**（UInt16 或 Bool），原始寄存器不受影响；写入时自动读-改-写，只改目标字节/位。

**ByteIndex**：`-1` 不启用；`0` 取重排后首寄存器高字节，`1` 取低字节。

| 原始寄存器 | `ByteIndex=0` | `ByteIndex=1` |
| --- | --- | --- |
| `0x1234` | `0x12`（18） | `0x34`（52） |

```json
{ "Name": "HighByte", "Address": 24, "DataType": "UInt16", "Transform": { "ByteIndex": 0 } }
{ "Name": "LowByte",  "Address": 24, "DataType": "UInt16", "Transform": { "ByteIndex": 1 } }
```

这两个点位共用地址 24；写入 `HighByte=100` 后寄存器变为 `0x6434`，`LowByte` 仍返回 52。

**BitField**：从字节流中提取连续位，`BitFieldStart` 是起始位（`bit0` 为最低位），`BitFieldLength` 为长度（1~16）。

| 原始寄存器 | 配置 | 结果 |
| --- | --- | --- |
| `0xABC5` | `start=4, length=4` | `0x0C`（12） |
| `0xABC5` | `start=0, length=8` | `0xC5`（197） |

```json
{ "Name": "StatusLevel", "Address": 25, "DataType": "UInt16",
  "Transform": { "BitFieldStart": 4, "BitFieldLength": 4 } }
```

写入时只覆盖这 4 位：上例写 `5` 后寄存器从 `0xABC5` 变为 `0xAB55`，高字节和低 4 位保持原样。

### 四、数值编码与标定（Bcd / Gray / Invert / Offset）

**Bcd**：8421 BCD 码与二进制互转，仅对整数类型有效（浮点/字符串自动忽略）。每个字节表示两位十进制数。

| 原始寄存器 | 解析结果 |
| --- | --- |
| `0x1234` | `1234` |
| `0x9999` | `9999` |

```json
{ "Name": "Counter", "DataType": "UInt16", "Transform": { "Bcd": true } }
```

**Gray**：反射格雷码与二进制互转，仅对整数类型有效。编码器每步只变一位，不会出现普通二进制进位时的中间跳变。

| 原始寄存器（格雷码） | 解析结果（二进制） |
| --- | --- |
| `0x0004` | `7` |
| `0x0006` | `4` |
| `0x0007` | `5` |

```json
{ "Name": "EncoderPosition", "DataType": "UInt16", "Transform": { "Gray": true } }
```

**Invert**：布尔取反，线圈、离散输入和寄存器位均生效，读写都取反。

| 原始值 | 对外值 |
| --- | --- |
| `true` | `false` |
| `false` | `true` |

```json
{ "Name": "FaultNC", "FunctionCode": 1, "Address": 2, "DataType": "Bool",
  "Transform": { "Invert": true } }
```

**Offset**：加性偏移，与 `Scale` 组合成 `最终值 = 原始值 × Scale + Offset`。写入时自动做逆运算 `(目标值 - Offset) / Scale`。

| 原始值 | Scale | Offset | 对外值 |
| --- | --- | --- | --- |
| 25 | 1 | 40 | 65 |
| 1250 | 0.1 | 0 | 125 |

```json
{ "Name": "MotorTemperature", "DataType": "UInt16",
  "Scale": 1.0, "Transform": { "Offset": 40 }, "Unit": "℃" }
```

### 五、组合与执行顺序

所有配置项可同时启用。读写按相反顺序执行，保证写入后回读一致：

```
读：寄存器 → 字节序重排 → 半字节交换 → 位反转 → 提取 → 类型解析 → 格雷码/BCD → 取反 → 缩放偏移
写：缩放偏移逆运算 → 取反 → BCD/格雷码逆运算 → 类型编码 → 提取回填(读-改-写) → 位反转 → 半字节交换 → 字节序重排 → 寄存器
```

组合示例（字节序 + 位级变换 + BCD）：

```json
{ "Name": "ComplexValue", "DataType": "UInt16", "ByteOrder": "CDAB", "SwapHighLow": true,
  "Transform": { "Bcd": true, "BitReverse": true, "NibbleSwap": true } }
```

注意事项：

- `Bcd` / `Gray` 同时启用时，读取先解格雷码再解 BCD，写入反向
- 提取类（`ByteIndex` / `BitField`）与位级变换叠加时，提取作用在**变换后**的字节流上
- 点位定义接口 `GET /{device}/points` 会返回完整 `transform` 对象，便于核对实际生效的配置

### 六、常见问题速查

| 现象 | 可能原因 | 解决 |
| --- | --- | --- |
| 数值字节颠倒（`0x1234` 读成 `0x3412`） | 寄存器内字节序不符 | `"ByteOrder": "CDAB"` |
| 两个寄存器顺序颠倒 | 字序不符 | `"SwapHighLow": true` |
| 字符串每两个字符对调 | 字内字节序 | `"ByteOrder": "CDAB"` |
| 字符串整体按字符对倒序 | 字序 | `"SwapHighLow": true` |
| 读数像十六进制却应为十进制（如 `0x1234` 应读作 1234） | BCD 编码 | `"Transform": { "Bcd": true }` |
| 编码器值在进位时跳动不连续 | 格雷码 | `"Transform": { "Gray": true }` |
| 布尔信号逻辑完全相反 | 常闭信号 | `"Transform": { "Invert": true }` |
| 读数整体偏差固定 | 零点偏移 | `"Transform": { "Offset": 偏差值 }` |
| 写入后同寄存器其它点位数据被覆盖 | 未用提取类配置 | 改用 `ByteIndex` 或 `BitFieldStart` |

Demo 里为每种转换都准备了演示点位，启动后调用 `/api/modbus/demo-plc/read/all` 可一次看到全部效果。

## REST API

统一响应结构：`{ "success": bool, "data": T, "error": string|null, "timestamp": "..." }`。

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/api/modbus/health` | 健康检查 |
| GET | `/api/modbus/devices` | 列出设备 |
| GET | `/api/modbus/status` | 设备连接状态 |
| GET | `/api/modbus/{device}/points` | 点位定义列表 |
| GET | `/api/modbus/{device}/points/{point}` | 读取单个点位 |
| GET | `/api/modbus/{device}/read/all` | 读取设备全部点位 |
| POST | `/api/modbus/{device}/read` | 批量读取：`{"points":["Temperature","Pressure"]}` |
| POST | `/api/modbus/{device}/write/{point}` | 写单点：`{"value": 25.5}` |
| POST | `/api/modbus/{device}/write` | 批量写：`{"values":{"Setpoint":25.5}}` |
| GET | `/api/modbus/{device}/registers?address=0&count=2&functionCode=3` | 直接读原始寄存器 |
| POST | `/api/modbus/{device}/registers` | 直接写：`{"address":0,"values":[1,2]}` |

> `/read/all` 和 `/read` 会自动合并相邻地址的同类点位，返回值的数量与顺序不变，但 Modbus 往返次数大幅减少。详见下节。

调用示例：

```bash
# 读取单点
curl http://localhost:5000/api/modbus/plc1/points/Temperature

# 写入单点
curl -X POST http://localhost:5000/api/modbus/plc1/write/Setpoint \
  -H "Content-Type: application/json" -d '{"value": 25.5}'
```

## 高并发与批量读取

### 并发边界

| 层次 | 行为 |
| --- | --- |
| HTTP 接入 | 全异步端点 + 单例无状态服务，可并发处理大量请求 |
| 不同设备 | 每台设备独立客户端与队列，完全并行 |
| 同一设备 | 单 TCP 连接、`SemaphoreSlim(1,1)` 串行化，避免事务 ID 与响应错配 |

单设备理论吞吐约等于 `1000 / (网络往返 + 从站响应)` 次/秒。超出处理能力的请求会排队，等待上限由 `QueueTimeoutMs` 控制。

### 合并读取

`GET /{device}/read/all` 与 `POST /{device}/read` 自动执行合并：

1. 按功能码分组（01 / 02 / 03 / 04 互不混合）
2. 组内按起始地址排序
3. 相邻、或间隔不超过 16 个地址单位，且合并后不超过协议上限（寄存器 125、位 2000）的区间合并为一次请求
4. 读回整段后，每个点位仍按自身的 `DataType` / `ByteOrder` / `Transform` / `Scale` 独立解析

demo 的 18 个点位原本需 18 次 TCP 往返，合并后只需 2 次。服务日志输出统计：

```
合并读取 demo-plc: 18 个点位 → 2 次 Modbus 请求（减少 16 次往返）
```

说明：

- 点位可以不连续，也可以重叠（例如把同一寄存器的高/低字节分别映射为两个点位），合并后各自解析互不干扰
- 间隔超过 16 的点位会拆成独立窗口，避免为少量数据读取大段无关地址
- 写入不参与合并，仍逐条串行执行，保证写操作的确定性

### 排队超时

设备级配置 `QueueTimeoutMs`，默认 5000ms：

```json
{
  "Name": "plc1",
  "Host": "192.168.1.10",
  "QueueTimeoutMs": 2000
}
```

- 请求在队列中等候超过该时间，立即返回 `success:false` 和 `设备 127.0.0.1:502 请求排队超时（2000ms），当前并发请求过多`
- 设为 `0` 表示不限制，请求会一直等待（高并发场景不推荐）
- 该超时只作用于本地排队，与单次通信的 `TimeoutMs`、`Retries` 相互独立

demo 可用环境变量现场演示慢设备下的快速失败：

```bash
DEMO_SLAVE_DELAY_MS=300 \                     # 模拟从站延迟 300ms
Modbus__Devices__0__QueueTimeoutMs=50 \       # 排队上限 50ms
dotnet run --project samples/YP.ModbusRestAPI.Demo -f net10.0
```

并发发起 5 个请求时，部分请求会在 50ms 内返回「排队超时」而非全部堆积等待。

## 从 1.1 升级到 1.2（当前版本）

1.2 新增批量合并读取与排队超时，**完全向后兼容**：`QueueTimeoutMs` 带默认值 5000，旧配置无需修改；合并读取对调用方透明，返回值的数量与顺序不变。

替换库包即可，把版本改为 `1.2.0`，`Program.cs` 与点位配置均无需改动。如需启用排队超时，给设备加一行 `QueueTimeoutMs`；如需让批量读取更激进/保守，可在代码层面调整 `ReadBatchPlanner.Plan(points, maxGap)` 的 `maxGap` 参数。

## 从 1.0 升级到 1.1

1.1 只新增了高低位转换能力，**完全向后兼容**：未配置 `Transform` 的点位行为与 1.0 完全一致，无需改动代码或批量改写配置。

**替换包**（项目引用 / DLL 引用 / NuGet 私服三选一）：

- 项目引用：直接指向新版源码项目，无需改动 `Program.cs` 中的 `AddModbusRestApi` / `UseModbusRestApi`
- DLL 引用：同时替换 `YP.ModbusRestAPI.Core.dll` 和 `YP.ModbusRestAPI.AspNetCore.dll`，按目标框架选 `net8.0` 或 `net10.0` 目录
- NuGet 私服：把 `bin/Release/YP.ModbusRestAPI.Core.1.1.0.nupkg` 和 `YP.ModbusRestAPI.AspNetCore.1.1.0.nupkg` 推到源，项目里把版本改为 `1.1.0`（接入包会自动带上核心包依赖）

**按需启用新转换**：只给需要的点位加 `Transform` 节点即可，例如把线圈信号改为常闭逻辑：

```json
{
  "Name": "FaultSignal",
  "FunctionCode": 1,
  "Address": 2,
  "DataType": "Bool",
  "Transform": { "Invert": true }
}
```

**验证**：调用 `GET /api/modbus/{device}/points` 确认返回了 `transform` 对象；调用读取接口确认值符合预期。

## 构建与测试

```bash
dotnet build                                   # 双目标构建
dotnet test tests/YP.ModbusRestAPI.Tests        # 运行单元测试
dotnet pack src/YP.ModbusRestAPI.Core -c Release
dotnet pack src/YP.ModbusRestAPI.AspNetCore -c Release
```

## 设计要点

- **并发**：每个 `ModbusTcpClient` 使用 `SemaphoreSlim` 串行化请求，避免 MBAP 事务 ID 与响应错配；不同设备之间完全并行。批量读取合并相邻区间以减少往返，排队等待受 `QueueTimeoutMs` 限制。
- **重连**：网络异常时丢弃连接并按配置重试，下一次请求自动重建 TCP 连接；协议异常（非法地址/值）直接返回，不做无意义重试。
- **错误语义**：点位不存在、设备离线、通信失败等均通过 `success:false` + `error` 表达；参数错误返回 400，未捕获异常由中间件转为 500/502。
- **扩展性**：`IModbusClientPool` / `IModbusPointService` 均为接口，可替换为自定义实现（如接入缓存、轮询采集、多协议网关）。
