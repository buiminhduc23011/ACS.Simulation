using System.Net;
using System.Text.Json;

namespace ACS.Simulator.API.Services.Pump;

public sealed record PumpTransactionInfo(
    string? State,
    int? StateCode,
    string? PendingReason,
    string? AgvName,
    bool? CommandAccepted,
    bool Busy);

public sealed record StartedWorkflow(long TransactionId, string Status);

internal sealed class PumpRetryableException(string message, int? retryAfterMs) : Exception(message)
{
    public int? RetryAfterMs { get; } = retryAfterMs;
}

internal sealed class PumpAuthException(string message) : Exception(message);

internal sealed class PumpNotFoundException : Exception;

/// <summary>Client gọi ACS Integration API cho pump (health/workflows/transactions).</summary>
public sealed class PumpAcsClient
{
    public const string ApiKeyHeader = "X-ACS-API-Key";
    private const string IntegrationApiPath = "/api/integration/v1";

    public async Task<List<WorkflowSummary>> ListWorkflowsAsync(
        HttpClient client, string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, $"{baseUrl}{IntegrationApiPath}/workflows", apiKey);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PumpRetryableException("list workflows timeout", null);
        }
        catch (HttpRequestException ex)
        {
            throw new PumpRetryableException($"list workflows: {Shorten(ex.Message)}", null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                throw new PumpAuthException($"list workflows {(int)response.StatusCode}");
            if (response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500)
                throw new PumpRetryableException($"list workflows {(int)response.StatusCode}", GetRetryAfterMs(response));
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"ACS returned {(int)response.StatusCode}: {Shorten(body)}");

            var workflows = new List<WorkflowSummary>();
            foreach (var item in JsonDocument.Parse(body).RootElement.EnumerateArray())
            {
                if (TryGetProperty(item, "id", out var id) && TryGetProperty(item, "name", out var name))
                    workflows.Add(new WorkflowSummary(id.GetInt32(), name.GetString() ?? ""));
            }
            return workflows;
        }
    }

    public async Task<(bool Reachable, string? Version)> CheckHealthAsync(
        HttpClient client, string baseUrl, string apiKey, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, $"{baseUrl}{IntegrationApiPath}/health", apiKey);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PumpRetryableException("ACS health timeout", null);
        }
        catch (HttpRequestException ex)
        {
            throw new PumpRetryableException($"ACS health: {Shorten(ex.Message)}", null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                throw new PumpAuthException($"health {(int)response.StatusCode}");
            if (response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500)
                throw new PumpRetryableException($"health {(int)response.StatusCode}", GetRetryAfterMs(response));
            var reachable = response.IsSuccessStatusCode;
            string? version = null;
            if (reachable)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                try
                {
                    if (TryGetProperty(JsonDocument.Parse(body).RootElement, "version", out var v))
                        version = v.GetString();
                }
                catch { }
            }
            return (reachable, version);
        }
    }

    public async Task<PumpTransactionInfo> GetTransactionAsync(
        HttpClient client, string baseUrl, string apiKey, long transactionId, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, $"{baseUrl}{IntegrationApiPath}/workflows/transactions/{transactionId}", apiKey);
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PumpRetryableException($"check tx {transactionId} timeout", null);
        }
        catch (HttpRequestException ex)
        {
            throw new PumpRetryableException($"check tx {transactionId}: {Shorten(ex.Message)}", null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.NotFound) throw new PumpNotFoundException();
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                throw new PumpAuthException($"check tx {transactionId} {(int)response.StatusCode}");
            if (response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500)
                throw new PumpRetryableException($"check tx {transactionId} {(int)response.StatusCode}", GetRetryAfterMs(response));
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"check tx {transactionId} failed {(int)response.StatusCode}: {Shorten(body)}");

            var json = JsonDocument.Parse(body).RootElement;
            var state = TryGetProperty(json, "state", out var s) ? s.GetString() : null;
            int? stateCode = TryGetProperty(json, "stateCode", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetInt32() : null;
            var pendingReason = TryGetProperty(json, "pendingReason", out var pr) && pr.ValueKind == JsonValueKind.String ? pr.GetString() : null;
            var agvName = TryGetProperty(json, "agvName", out var an) && an.ValueKind == JsonValueKind.String ? an.GetString() : null;
            bool? commandAccepted = TryGetProperty(json, "commandAccepted", out var ca) && ca.ValueKind is JsonValueKind.True or JsonValueKind.False ? ca.GetBoolean() : null;
            var busy = stateCode is 1 or 2 || state is "Pending" or "Created" or "Running";
            return new PumpTransactionInfo(state, stateCode, pendingReason, agvName, commandAccepted, busy);
        }
    }

    public async Task<StartedWorkflow> StartWorkflowAsync(
        HttpClient client, string baseUrl, string apiKey, int workflowId, string correlationId, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Post, $"{baseUrl}{IntegrationApiPath}/workflows/{workflowId}/start", apiKey);
        request.Content = new StringContent($"{{\"correlationId\":\"{correlationId}\"}}", System.Text.Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PumpRetryableException($"start wf {workflowId} timeout", null);
        }
        catch (HttpRequestException ex)
        {
            throw new PumpRetryableException($"start wf {workflowId}: {Shorten(ex.Message)}", null);
        }

        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                throw new PumpAuthException($"start wf {workflowId} {(int)response.StatusCode}");
            if (response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500)
                throw new PumpRetryableException($"start wf {workflowId} {(int)response.StatusCode}", GetRetryAfterMs(response));
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException($"start failed {(int)response.StatusCode}: {Shorten(body)}");
            var json = JsonDocument.Parse(body).RootElement;
            var txId = TryGetProperty(json, "transactionId", out var tx) ? tx.GetInt64() : 0L;
            var status = TryGetProperty(json, "status", out var st) ? st.GetString() ?? "?" : "?";
            if (txId <= 0) throw new InvalidOperationException("start response missing transactionId");
            return new StartedWorkflow(txId, status);
        }
    }

    public async Task<string> CancelTransactionAsync(
        HttpClient client, string baseUrl, string apiKey, long transactionId, CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Post, $"{baseUrl}{IntegrationApiPath}/workflows/transactions/{transactionId}/cancel", apiKey);
        request.Content = new StringContent("{\"reason\":\"Cancelled from simulator pump\"}", System.Text.Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new PumpRetryableException("cancel timeout", null);
        }
        catch (HttpRequestException ex)
        {
            throw new PumpRetryableException($"cancel: {Shorten(ex.Message)}", null);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) throw new PumpNotFoundException();
            if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                throw new PumpAuthException($"cancel {(int)response.StatusCode}");
            if (response.StatusCode == (HttpStatusCode)429 || (int)response.StatusCode >= 500)
                throw new PumpRetryableException($"cancel {(int)response.StatusCode}", GetRetryAfterMs(response));
            if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.Accepted)
                throw new InvalidOperationException($"cancel failed {(int)response.StatusCode}: {Shorten(body)}");
            return body;
        }
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string url, string apiKey)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.TryAddWithoutValidation(ApiKeyHeader, apiKey);
        return request;
    }

    private static int? GetRetryAfterMs(HttpResponseMessage response)
    {
        try
        {
            var retryAfter = response.Headers.RetryAfter;
            if (retryAfter is null) return null;
            if (retryAfter.Delta.HasValue) return Math.Max(0, (int)retryAfter.Delta.Value.TotalMilliseconds);
            if (retryAfter.Date.HasValue)
            {
                var ms = (retryAfter.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds;
                return ms > 0 ? (int)ms : 0;
            }
        }
        catch { }
        return null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string Shorten(string? text)
        => string.IsNullOrWhiteSpace(text) ? "" : text.Length <= 160 ? text : text[..160];
}
