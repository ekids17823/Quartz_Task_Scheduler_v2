using Microsoft.AspNetCore.Mvc;
using Scheduler.Core.Models;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/health")]
public sealed class HealthController : ControllerBase
{
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<ApiHealthInfo> Get()
    {
        return Ok(new ApiHealthInfo
        {
            ServerTimeUtc = DateTime.UtcNow,
            ProcessId = Environment.ProcessId,
            RequestId = HttpContext.TraceIdentifier
        });
    }
}
