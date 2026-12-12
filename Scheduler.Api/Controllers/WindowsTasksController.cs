using System.Text;
using Microsoft.AspNetCore.Mvc;
using Scheduler.Api.Services;
using Scheduler.Core.Helpers;
using Scheduler.Core.Models;
using Scheduler.Core.Services;

namespace Scheduler.Api.Controllers;

[ApiController]
[Route("api/windows-tasks")]
public sealed class WindowsTasksController : ControllerBase
{
    public const int MaxConvertItems = 500;
    public const int MaxXmlBytes = 1024 * 1024; // 1 MB

    private readonly IWindowsTaskSource _taskSource;
    private readonly IWindowsTaskDisabler? _taskDisabler;

    public WindowsTasksController(IWindowsTaskSource taskSource, IWindowsTaskDisabler? taskDisabler = null)
    {
        _taskSource = taskSource;
        _taskDisabler = taskDisabler;
    }

    [HttpGet]
    public ActionResult<LocalWindowsTasksResponse> GetLocalTasks([FromQuery] bool includeMicrosoft = false)
    {
        return Ok(_taskSource.ListTasks(includeMicrosoft));
    }

    [HttpPost("convert")]
    public ActionResult<List<WindowsTaskConversion>> ConvertXmlTasks([FromBody] List<WindowsTaskConvertItem>? items)
    {
        if (items == null || items.Count == 0)
        {
            return BadRequest("請提供至少一筆 Windows 工作 XML。");
        }

        if (items.Count > MaxConvertItems)
        {
            return BadRequest($"單次最多只能轉換 {MaxConvertItems} 筆工作，目前送出 {items.Count} 筆。");
        }

        foreach (var item in items)
        {
            if (item == null) continue;
            var xmlBytes = Encoding.UTF8.GetByteCount(item.Xml ?? string.Empty);
            if (xmlBytes > MaxXmlBytes)
            {
                return BadRequest($"工作「{item.Path}」的 XML 大小為 {xmlBytes} 位元組，超過單份 1 MB 上限。");
            }
        }

        var results = items.Select(item => item == null
            ? new WindowsTaskConversion { Status = "Unsupported", Notes = { "工作資料不可空白。" } }
            : ConvertAndValidate(item.Path, item.Xml)).ToList();
        return Ok(results);
    }

    [HttpPost("convert-local")]
    public ActionResult<List<WindowsTaskConversion>> ConvertLocalTasks([FromBody] ConvertLocalWindowsTasksRequest? request)
    {
        if (request?.Paths == null || request.Paths.Count == 0)
        {
            return BadRequest("請提供至少一個本機工作路徑。");
        }

        if (request.Paths.Count > MaxConvertItems)
        {
            return BadRequest($"單次最多只能轉換 {MaxConvertItems} 筆工作，目前送出 {request.Paths.Count} 筆。");
        }

        var readResults = _taskSource.ReadTasksXml(request.Paths);
        var results = new List<WindowsTaskConversion>(readResults.Count);

        foreach (var (path, xml, error) in readResults)
        {
            if (!string.IsNullOrWhiteSpace(error) || xml == null)
            {
                results.Add(new WindowsTaskConversion
                {
                    SourcePath = path,
                    Status = "Unsupported",
                    Notes = { error ?? "無法讀取工作 XML" }
                });
                continue;
            }

            var xmlBytes = Encoding.UTF8.GetByteCount(xml);
            if (xmlBytes > MaxXmlBytes)
            {
                results.Add(new WindowsTaskConversion
                {
                    SourcePath = path,
                    Status = "Unsupported",
                    Notes = { $"XML 大小為 {xmlBytes} 位元組，超過單份 1 MB 上限。" }
                });
                continue;
            }

            results.Add(ConvertAndValidate(path, xml));
        }

        return Ok(results);
    }

    [HttpPost("disable")]
    public ActionResult<DisableWindowsTasksResponse> DisableLocalTasks([FromBody] DisableWindowsTasksRequest? request)
    {
        if (request?.Paths == null || request.Paths.Count == 0)
        {
            return BadRequest("請提供至少一個本機工作路徑。");
        }

        if (request.Paths.Count > MaxConvertItems)
        {
            return BadRequest($"單次最多只能停用 {MaxConvertItems} 筆工作，目前送出 {request.Paths.Count} 筆。");
        }

        if (_taskDisabler == null)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, "工作停用服務尚未設定。");
        }

        return Ok(_taskDisabler.DisableTasks(request.Paths));
    }

    private static WindowsTaskConversion ConvertAndValidate(string path, string xml)
    {
        var conversion = WindowsTaskXmlConverter.Convert(path, xml);
        if (conversion.Request != null)
        {
            try
            {
                ScheduleRequestValidator.Validate(conversion.Request);
            }
            catch (ArgumentException ex)
            {
                conversion.ValidationErrors.Add(ex.Message);
            }
        }

        return conversion;
    }
}
