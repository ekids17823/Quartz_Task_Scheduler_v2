using Microsoft.AspNetCore.Mvc;
using Scheduler.Api.Services;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/logs")]
public class LogsController : ControllerBase
{
    private readonly IJobLogQueryService _jobLogQueryService;

    public LogsController(IJobLogQueryService jobLogQueryService)
    {
        _jobLogQueryService = jobLogQueryService;
    }

    [HttpGet]
    public async Task<IActionResult> GetLogs(
        [FromQuery] DateTime? fromUtc = null,
        [FromQuery] DateTime? toUtc = null,
        [FromQuery] DateTime? from = null,
        [FromQuery] DateTime? to = null,
        [FromQuery] string? eventIds = null,
        [FromQuery] string? group = null,
        [FromQuery] string? name = null,
        [FromQuery] bool onlyResults = true,
        [FromQuery] int? limit = null,
        [FromQuery] int? offset = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveTo = JobsController.NormalizeQueryUtc(toUtc ?? to) ?? DateTime.UtcNow;
        var effectiveFrom = JobsController.NormalizeQueryUtc(fromUtc ?? from) ?? effectiveTo.AddHours(-24);

        if (JobsController.TryValidateLogQuery(effectiveFrom, effectiveTo, limit, offset, out var error, maxLimit: 1000, maxDays: 31))
        {
            return BadRequest(error);
        }

        List<int>? parsedEventIds = null;
        if (!string.IsNullOrWhiteSpace(eventIds))
        {
            parsedEventIds = new List<int>();
            foreach (var rawToken in eventIds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!int.TryParse(rawToken, out int id))
                {
                    return BadRequest($"eventIds 格式無效：{rawToken}");
                }

                parsedEventIds.Add(id);
            }
        }

        var logs = await _jobLogQueryService.QueryLogsAsync(
            effectiveFrom,
            effectiveTo,
            parsedEventIds,
            group,
            name,
            onlyResults,
            limit ?? 200,
            offset ?? 0,
            cancellationToken);

        return Ok(logs);
    }
}
