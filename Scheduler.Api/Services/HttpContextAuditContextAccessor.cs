namespace Scheduler.Api.Services;

using Scheduler.Core.Services;

/// <summary>
/// 從 HTTP 請求標頭讀取客戶端操作人員與機器名稱（僅供稽核紀錄追查參考，非安全驗證機制）。
/// </summary>
public class HttpContextAuditContextAccessor : IAuditContextAccessor
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpContextAuditContextAccessor(IHttpContextAccessor httpContextAccessor)
    {
        _httpContextAccessor = httpContextAccessor;
    }

    public string? GetClientUser()
    {
        var values = _httpContextAccessor.HttpContext?.Request.Headers["X-Client-User"];
        return values.HasValue ? values.Value.ToString() : null;
    }

    public string? GetClientMachine()
    {
        var values = _httpContextAccessor.HttpContext?.Request.Headers["X-Client-Machine"];
        return values.HasValue ? values.Value.ToString() : null;
    }
}
