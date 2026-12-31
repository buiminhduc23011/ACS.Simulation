using System.Net;
using System.Text;
using ACS.Simulator.API.Core.Services;
using ACS.Simulator.API.Services.Pump;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class PumpInfrastructureTests
{
    [Fact]
    public void PumpStateStore_SaveThenLoad_RoundTripsAndCleansTempFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acs-pump-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "pump-state.json");
            var store = new PumpStateStore(file);
            store.Save(new PumpPersistedState
            {
                BaseUrl = "http://acs.local",
                ApiKey = "secret",
                IntervalSeconds = 7,
                TargetRunning = 3,
                Enabled = true,
                WorkflowIds = [1, 2],
                Runtimes = new Dictionary<int, WorkflowRuntime>
                {
                    [1] = new() { WorkflowId = 1, LastTransactionId = 99, LastState = "Running", StartedCount = 4 }
                },
                RetiredSeq = new Dictionary<int, int> { [5] = 7 }
            });

            Assert.True(File.Exists(file));
            Assert.False(File.Exists(file + ".tmp"));
            var loaded = store.Load();
            Assert.NotNull(loaded);
            Assert.Equal("http://acs.local", loaded!.BaseUrl);
            Assert.Equal(7, loaded.IntervalSeconds);
            Assert.Equal(3, loaded.TargetRunning);
            Assert.True(loaded.Enabled);
            Assert.Equal([1, 2], loaded.WorkflowIds);
            Assert.Equal(99, loaded.Runtimes[1].LastTransactionId);
            Assert.Equal(7, loaded.RetiredSeq[5]);

            File.WriteAllText(file, "{broken json");
            Assert.Null(store.Load());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task PumpAcsClient_GetTransactionAndAuthErrors_ParseResponses()
    {
        var handler = new StubHttpHandler(request =>
        {
            Assert.Equal("key-123", request.Headers.GetValues(PumpAcsClient.ApiKeyHeader).Single());
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/transactions/10", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"state":"Running","stateCode":2,"pendingReason":null,"agvName":"K01","commandAccepted":true}""");
            if (path.EndsWith("/transactions/11", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (path.EndsWith("/workflows", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            if (path.EndsWith("/health", StringComparison.Ordinal))
                return Json(HttpStatusCode.OK, """{"version":"1.2.3"}""");
            if (path.EndsWith("/workflows/5/start", StringComparison.Ordinal))
            {
                var body = request.Content!.ReadAsStringAsync().Result;
                Assert.Contains("pump-5-1", body);
                return Json(HttpStatusCode.OK, """{"transactionId":77,"status":"Pending"}""");
            }
            if (path.EndsWith("/transactions/77/cancel", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.Accepted) { Content = new StringContent("accepted") };
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var client = new HttpClient(handler);
        var acs = new PumpAcsClient();

        var tx = await acs.GetTransactionAsync(client, "http://acs", "key-123", 10, CancellationToken.None);
        Assert.Equal("Running", tx.State);
        Assert.Equal(2, tx.StateCode);
        Assert.Equal("K01", tx.AgvName);
        Assert.True(tx.CommandAccepted);
        Assert.True(tx.Busy);

        await Assert.ThrowsAsync<PumpNotFoundException>(() =>
            acs.GetTransactionAsync(client, "http://acs", "key-123", 11, CancellationToken.None));
        await Assert.ThrowsAsync<PumpAuthException>(() =>
            acs.ListWorkflowsAsync(client, "http://acs", "key-123", CancellationToken.None));

        var health = await acs.CheckHealthAsync(client, "http://acs", "key-123", CancellationToken.None);
        Assert.True(health.Reachable);
        Assert.Equal("1.2.3", health.Version);

        var started = await acs.StartWorkflowAsync(client, "http://acs", "key-123", 5, "pump-5-1", CancellationToken.None);
        Assert.Equal(77, started.TransactionId);
        Assert.Equal("Pending", started.Status);

        var cancelBody = await acs.CancelTransactionAsync(client, "http://acs", "key-123", 77, CancellationToken.None);
        Assert.Equal("accepted", cancelBody);
    }

    [Fact]
    public async Task PumpAcsClient_ListWorkflows_ReturnsParsedList()
    {
        var handler = new StubHttpHandler(_ => Json(HttpStatusCode.OK, """[{"id":1,"name":"A"},{"id":2,"name":"B"}]"""));
        using var client = new HttpClient(handler);
        var workflows = await new PumpAcsClient().ListWorkflowsAsync(client, "http://acs", "k", CancellationToken.None);
        Assert.Equal(2, workflows.Count);
        Assert.Equal("B", workflows[1].Name);
    }

    [Fact]
    public async Task PumpThrottle_RecordsMinuteMetrics()
    {
        var throttle = new PumpThrottle();
        throttle.RecordRequest();
        throttle.RecordRequest();
        throttle.RecordError();
        var (requests, errors) = throttle.GetMinuteCounts();
        Assert.Equal(2, requests);
        Assert.Equal(1, errors);
        await throttle.WaitForRateSlotAsync(2, CancellationToken.None);
    }

    [Fact]
    public void MqttReconnectBackoff_ExponentialAndCapped()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), MqttReconnectBackoff.Next(TimeSpan.Zero));
        Assert.Equal(TimeSpan.FromSeconds(2), MqttReconnectBackoff.Next(TimeSpan.FromSeconds(1)));
        Assert.Equal(TimeSpan.FromSeconds(4), MqttReconnectBackoff.Next(TimeSpan.FromSeconds(2)));
        Assert.Equal(TimeSpan.FromSeconds(30), MqttReconnectBackoff.Next(TimeSpan.FromSeconds(16)));
        Assert.Equal(TimeSpan.FromSeconds(30), MqttReconnectBackoff.Next(TimeSpan.FromSeconds(30)));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(respond(request));
    }
}
