using System.Text;
using Microsoft.AspNetCore.Mvc;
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
            var xmlBytes = Encoding.UTF8.GetByteCount(item.Xml ?? string.Empty);
            if (xmlBytes > MaxXmlBytes)
            {
                return BadRequest($"工作「{item.Path}」的 XML 大小為 {xmlBytes} 位元組，超過單份 1 MB 上限。");
            }
        }

        var results = items.Select(item => ConvertAndValidate(item.Path, item.Xml)).ToList();
        return Ok(results);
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
