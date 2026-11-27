namespace YP.ModbusRestAPI.AspNetCore.Models;

/// <summary>
/// 统一 REST 响应包装。业务失败也返回 HTTP 200，通过 Success / Error 表达，
/// 调用方只需判断 Success 字段，无需处理多种错误状态码。
/// </summary>
public sealed record ApiResponse<T>(bool Success, T? Data, string? Error, DateTimeOffset Timestamp)
{
    public static ApiResponse<T> Ok(T data) => new(true, data, null, DateTimeOffset.UtcNow);
    public static ApiResponse<T> Fail(string error) => new(false, default, error, DateTimeOffset.UtcNow);
}

/// <summary>写入单点请求体。</summary>
public sealed record WritePointRequest(object? Value);

/// <summary>批量读取请求体。</summary>
public sealed record BatchReadRequest(List<string> Points);

/// <summary>批量写入请求体，键为点位名称。</summary>
public sealed record BatchWriteRequest(Dictionary<string, object?> Values);

/// <summary>直接读寄存器请求（查询参数绑定）。</summary>
public sealed record RegisterReadQuery(int Address, int Count, int FunctionCode = 3);

/// <summary>直接写寄存器请求体。</summary>
public sealed record RegisterWriteRequest(int Address, List<int> Values);
