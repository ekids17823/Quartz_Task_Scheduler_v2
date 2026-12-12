using System.Reflection;
using Scheduler.Core.Constants;
using Scheduler.Core.Models;
using Scheduler.Ui.ViewModels;
using Xunit;

namespace Scheduler.Tests;

public sealed class EventDescriptionsTests
{
    [Fact]
    public void A7_SchedulerEventDescriptions_CoversAllEventIdsAnd145_UnknownReturnsEmpty()
    {
        var expected = new Dictionary<int, string>
        {
            [410] = "已更新 API 識別",
            [100] = "工作已開始",
            [107] = "排程觸發",
            [110] = "手動觸發",
            [129] = "已建立處理程序",
            [200] = "動作已啟動",
            [201] = "成功",
            [203] = "執行失敗",
            [322] = "依並發規則略過",
            [323] = "依每週間隔略過",
            [328] = "已終止",
            [330] = "錯過排程",
            [331] = "超過補跑時間窗",
            [332] = "已停用略過",
            [106] = "已建立",
            [140] = "已更新",
            [141] = "已刪除",
            [142] = "已停用",
            [143] = "已啟用",
            [144] = "觸發器已重建",
            [145] = "已重新命名"
        };

        var allConstants = typeof(SchedulerEventIds)
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && !f.IsInitOnly && f.FieldType == typeof(int))
            .Select(f => (int)f.GetRawConstantValue()!)
            .ToArray();

        Assert.Equal(expected.Keys.OrderBy(x => x), allConstants.OrderBy(x => x));

        foreach (var (eventId, title) in expected)
        {
            Assert.Equal(title, SchedulerEventDescriptions.GetTitle(eventId));

            var jobVm = new JobLogEntryViewModel(new JobLogEntry { EventId = eventId });
            Assert.Equal(title, jobVm.EventTitle);

            var sysVm = new SystemLogEntryViewModel(new AuditLogEntry { EventId = eventId });
            Assert.Equal(title, sysVm.EventTitle);
        }

        Assert.Equal(string.Empty, SchedulerEventDescriptions.GetTitle(99999));
        Assert.Equal(string.Empty, new JobLogEntryViewModel(new JobLogEntry { EventId = -1 }).EventTitle);
    }
}
