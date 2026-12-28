using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NepPOS.Application.Sms;

namespace NepPOS.Infrastructure.Adapters.Sms;

/// <summary>
/// Sends texts through the shop's own SMS account: ClickSend (REST v3, up to 1000 a request) or Sparrow SMS (v2,
/// comma-separated numbers, 100 a request). Problems are returned, never thrown.
/// </summary>
public sealed class HttpSmsSender : ISmsSender
{
    private const int ClickSendBatch = 1000;
    private const int SparrowBatch = 100;

    private readonly HttpClient _http;
    private readonly ILogger<HttpSmsSender> _logger;

    public HttpSmsSender(HttpClient http, ILogger<HttpSmsSender> logger) => (_http, _logger) = (http, logger);

    public async Task<SmsResult> SendAsync(SmsSettings settings, IReadOnlyList<string> numbers, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(numbers);
        if (!settings.IsReady)
            return new SmsResult(0, numbers.Count, "Set up the SMS account first.");
        if (numbers.Count == 0 || string.IsNullOrWhiteSpace(text))
            return new SmsResult(0, 0, null);

        var (sent, failed) = (0, 0);
        string? problem = null;
        var batch = settings.Provider == SmsProvider.ClickSend ? ClickSendBatch : SparrowBatch;
        foreach (var chunk in numbers.Distinct().Chunk(batch))
        {
            try
            {
                var error = settings.Provider == SmsProvider.ClickSend
                    ? await ClickSendAsync(settings, chunk, text, cancellationToken)
                    : await SparrowAsync(settings, chunk, text, cancellationToken);
                if (error is null) sent += chunk.Length;
                else (failed, problem) = (failed + chunk.Length, error);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                _logger.LogWarning(ex, "SMS send failed");
                (failed, problem) = (failed + chunk.Length, "Can't reach the SMS company. Check the internet and try again.");
            }
        }
        return new SmsResult(sent, failed, problem);
    }

    private async Task<string?> ClickSendAsync(SmsSettings settings, string[] numbers, string text, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://rest.clicksend.com/v3/sms/send");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.Username}:{settings.ApiKey}")));
        var from = settings.From.Trim();
        request.Content = JsonContent.Create(new
        {
            messages = numbers.Select(n => from.Length > 0
                ? (object)new { source = "neppos", body = text, to = n, from }
                : new { source = "neppos", body = text, to = n }).ToList()
        });
        using var response = await _http.SendAsync(request, cancellationToken);
        if (response.IsSuccessStatusCode)
            return null;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        _logger.LogWarning("ClickSend answered {Status}: {Body}", (int)response.StatusCode, body);
        return (int)response.StatusCode == 401
            ? "ClickSend doesn't accept the username or API key."
            : $"ClickSend answered {(int)response.StatusCode}. Check the account has credit.";
    }

    private async Task<string?> SparrowAsync(SmsSettings settings, string[] numbers, string text, CancellationToken cancellationToken)
    {
        // Sparrow wants Nepal's 10-digit numbers, without +977.
        var local = numbers.Select(n => n.StartsWith("+977") ? n[4..] : n.TrimStart('+')).ToList();
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = settings.ApiKey,
            ["from"] = settings.From.Trim(),
            ["to"] = string.Join(",", local),
            ["text"] = text
        });
        using var response = await _http.PostAsync("https://api.sparrowsms.com/v2/sms/", content, cancellationToken);
        if (response.IsSuccessStatusCode)
            return null;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        _logger.LogWarning("Sparrow SMS answered {Status}: {Body}", (int)response.StatusCode, body);
        return (int)response.StatusCode == 401 || body.Contains("token", StringComparison.OrdinalIgnoreCase)
            ? "Sparrow SMS doesn't accept the token or the sender identity."
            : $"Sparrow SMS answered {(int)response.StatusCode}. Check the account has credit.";
    }
}
