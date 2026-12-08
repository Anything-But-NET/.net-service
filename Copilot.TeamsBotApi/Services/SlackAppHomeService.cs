using System.Text.Json;
using Copilot.Contracts;
using Copilot.TeamsBotApi.Controllers;
using Copilot.TeamsBotApi.Helpers;
using Copilot.TeamsBotApi.Resources;
using Microsoft.Extensions.Localization;

namespace Copilot.TeamsBotApi.Services;

public interface ISlackAppHomeService
{
    Task PublishHomeTabAsync(
        string userId,
        int page = 0,
        int size = 5,
        string? status = null,
        CancellationToken cancellationToken = default);
}

public sealed class SlackAppHomeService : ISlackAppHomeService
{
    private const int DefaultBackendTimeoutSeconds = 30;

    private readonly ISlackApiClient _slackApiClient;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration _configuration;
    private readonly IStringLocalizer<BotMessages> _localizer;
    private readonly ILogger<SlackAppHomeService> _logger;

    public SlackAppHomeService(
        ISlackApiClient slackApiClient,
        IHttpClientFactory httpClientFactory,
        IConfiguration configuration,
        IStringLocalizer<BotMessages> localizer,
        ILogger<SlackAppHomeService> logger)
    {
        _slackApiClient = slackApiClient;
        _httpClientFactory = httpClientFactory;
        _configuration = configuration;
        _localizer = localizer;
        _logger = logger;
    }

    public async Task PublishHomeTabAsync(
        string userId,
        int page = 0,
        int size = 5,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        var safePage = Math.Max(0, page);
        var safeSize = SlackMessageFormatter.NormalizeAppHomePageSize(size);
        var normalizedStatus = SlackMessageFormatter.NormalizeEscalationStatusFilter(status);

        try
        {
            var title = GetLocalized("AppHomeTitle", "Escalation Ledger");
            var subtitle = GetLocalized("AppHomeSubtitle", "Traceable record of questions routed to human review.");
            var refreshText = GetLocalized("AppHomeRefreshButton", "Refresh");
            var emptyText = GetLocalized("AppHomeEmpty", "No escalations match the current filter.");

            try
            {
                var email = await _slackApiClient.GetUserEmailAsync(userId);
                if (string.IsNullOrWhiteSpace(email))
                {
                    await TryPublishErrorViewAsync(
                        userId,
                        title,
                        subtitle,
                        refreshText,
                        emptyText,
                        GetLocalized("EmailNotFound", "Could not identify your email in the system."),
                        normalizedStatus,
                        safeSize);
                    return;
                }

                var baseEscalationUrl = SlackInteractionsController.ResolveEscalationApiUrl(_configuration);
                var requestUrl = $"{baseEscalationUrl}?requester_email={Uri.EscapeDataString(email)}&page={safePage}&size={safeSize}";
                if (normalizedStatus is not null)
                {
                    requestUrl += $"&status={Uri.EscapeDataString(normalizedStatus)}";
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(GetBackendTimeoutSeconds()));

                var client = _httpClientFactory.CreateClient("JavaCore");
                using var response = await client.GetAsync(requestUrl, timeoutCts.Token);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning(
                        "Failed to fetch user escalations for App Home (Status: {StatusCode}).",
                        (int)response.StatusCode);

                    await TryPublishErrorViewAsync(
                        userId,
                        title,
                        subtitle,
                        refreshText,
                        emptyText,
                        GetLocalized("AppHomeLoadFailed", "Core ledger unavailable. Retry via Refresh."),
                        normalizedStatus,
                        safeSize);
                    return;
                }

                var pageData = await response.Content.ReadFromJsonAsync<UserEscalationsPage>(timeoutCts.Token);
                var view = SlackMessageFormatter.BuildAppHomeView(
                    title,
                    subtitle,
                    refreshText,
                    emptyText,
                    pageData,
                    null,
                    normalizedStatus,
                    safeSize);

                await _slackApiClient.PublishHomeViewAsync(userId, view);
            }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
            {
                _logger.LogWarning(ex, "Error while publishing Slack App Home view for user {UserId}.", userId);
                await TryPublishErrorViewAsync(
                    userId,
                    title,
                    subtitle,
                    refreshText,
                    emptyText,
                    GetLocalized("AppHomeLoadFailed", "Core ledger unavailable. Retry via Refresh."),
                    normalizedStatus,
                    safeSize);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled error while publishing Slack App Home view for user {UserId}.", userId);
        }
    }

    private async Task TryPublishErrorViewAsync(
        string userId,
        string title,
        string subtitle,
        string refreshText,
        string emptyText,
        string errorMessage,
        string? normalizedStatus,
        int safeSize)
    {
        try
        {
            var errorView = SlackMessageFormatter.BuildAppHomeView(
                title,
                subtitle,
                refreshText,
                emptyText,
                null,
                errorMessage,
                normalizedStatus,
                safeSize);
            await _slackApiClient.PublishHomeViewAsync(userId, errorView);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish error Slack App Home view for user {UserId}.", userId);
        }
    }

    private string GetLocalized(string key, string fallback)
    {
        var localized = _localizer[key];
        return localized.ResourceNotFound ? fallback : localized.Value;
    }

    private int GetBackendTimeoutSeconds()
    {
        var raw = _configuration["JavaCore:TimeoutSeconds"];
        return int.TryParse(raw, out var parsed)
            ? Math.Max(1, parsed)
            : DefaultBackendTimeoutSeconds;
    }
}
