using Microsoft.AspNetCore.Mvc;
using Quartz;
using Quartz.Spi;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/triggers")]
public sealed class TriggersController : ControllerBase
{
    private readonly ITriggerFactory _triggerFactory;

    public TriggersController(ITriggerFactory triggerFactory)
    {
        _triggerFactory = triggerFactory;
    }

    [HttpPost("preview")]
    public ActionResult<TriggerPreviewResponse> Preview([FromBody] TriggerPreviewRequest request)
    {
        if (request?.Trigger == null)
        {
            return BadRequest("請提供觸發器設定。");
        }

        try
        {
            TriggerValidationHelper.ValidateTrigger(request.Trigger);
            int targetCount = Math.Clamp(request.Count, 1, 50);
            int weeklyInterval = request.Trigger.WeeklyInterval ?? 1;
            int computeLimit = weeklyInterval > 1 ? Math.Min(1000, targetCount * weeklyInterval * 10) : targetCount;

            var built = _triggerFactory.BuildForCreate(
                new JobKey("PreviewJob", "PreviewGroup"),
                request.Trigger,
                request.MisfireActionFireAndProceed,
                misfireGraceMinutes: request.MisfireGraceMinutes);

            var response = new TriggerPreviewResponse();
            if (built is IOperableTrigger operable)
            {
                var fireTimes = TriggerUtils.ComputeFireTimes(operable, null, computeLimit);
                var anchorSunday = WeeklyIntervalHelper.ResolveAnchorSunday(
                    built.JobDataMap,
                    request.Trigger.StartAt ?? built.StartTimeUtc);

                foreach (var ft in fireTimes)
                {
                    if (weeklyInterval > 1 && !WeeklyIntervalHelper.IsActiveWeek(anchorSunday, weeklyInterval, ft))
                    {
                        continue;
                    }

                    response.NextFireTimesUtc.Add(ft);
                    response.NextFireTimesLocal.Add(ft.ToLocalTime().DateTime);
                    if (response.NextFireTimesLocal.Count >= targetCount)
                    {
                        break;
                    }
                }
            }

            return Ok(response);
        }
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (SchedulerException ex)
        {
            return BadRequest($"排程設定無效：{ex.Message}");
        }
        catch (FormatException ex)
        {
            return BadRequest($"排程設定格式無效：{ex.Message}");
        }
    }
}
