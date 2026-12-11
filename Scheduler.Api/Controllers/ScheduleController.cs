using Microsoft.AspNetCore.Mvc;
using Scheduler.Api.Services;
using Scheduler.Core.Models;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/schedule")]
public sealed class ScheduleController : ControllerBase
{
    private readonly IUpcomingScheduleService _upcomingScheduleService;

    public ScheduleController(IUpcomingScheduleService upcomingScheduleService)
    {
        _upcomingScheduleService = upcomingScheduleService;
    }

    [HttpGet("upcoming")]
    public async Task<ActionResult<UpcomingScheduleResponse>> GetUpcoming(
        [FromQuery] int hours = 24,
        CancellationToken cancellationToken = default)
    {
        if (hours < 1 || hours > 168)
        {
            return BadRequest("hours 參數必須介於 1 至 168 之間。");
        }

        return Ok(await _upcomingScheduleService.GetUpcomingAsync(hours, null, cancellationToken));
    }
}
