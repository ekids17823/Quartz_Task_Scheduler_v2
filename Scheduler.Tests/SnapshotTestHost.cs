using System.Net.Http;
using Scheduler.Ui.Services;
using Scheduler.Ui.ViewModels;

namespace Scheduler.Tests;

// Keep startup and timer probes from replacing test snapshots with live jobs.
internal static class SnapshotTestHost
{
    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable));
    }

    internal static MainViewModel CreateViewModel() =>
        new(new SchedulerApiService(new HttpClient(new OfflineHandler()) { BaseAddress = new Uri("http://snapshot.invalid/") }));
}
