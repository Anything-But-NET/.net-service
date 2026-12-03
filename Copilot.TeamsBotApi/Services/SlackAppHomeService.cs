using System.Text.Json;
using Copilot.Contracts;
using Copilot.TeamsBotApi.Controllers;
using Copilot.TeamsBotApi.Helpers;
using Copilot.TeamsBotApi.Resources;
using Microsoft.Extensions.Localization;

namespace Copilot.TeamsBotApi.Services;

public interface ISlackAppHomeService
{
    Task PublishHomeTabAsync(string userId, int page = 0, int size = 20, CancellationToken cancellationToken = default);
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
        int size = 20,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        var safePage = Math.Max(0, page);
        var safeSize = Math.Clamp(size, 1, 100);

        var title = GetLocalized("AppHomeTitle", "Your Escalations");
        var subtitle = GetLocalized("AppHomeSubtitle", "Track questions you sent for expert review.");
        var refreshText = GetLocalized("AppHomeRefreshButton", "Refresh");
        var emptyText = GetLocalized("AppHomeEmpty", "You have no escalations yet.");

        try
        {
            var email = await _slackApiClient.GetUserEmailAsync(userId);
            if (string.IsNullOrWhiteSpace(email))
            {
                var emailErrorView = SlackMessageFormatter.BuildAppHomeView(
                    title,
                    subtitle,
                    refreshText,
                    emptyText,
                    null,
                    GetLocalized("EmailNotFound", "Could not identify your email in the system."));
                await _slackApiClient.PublishHomeViewAsync(userId, emailErrorView);
                return;
            }

            var baseEscalationUrl = SlackInteractionsController.ResolveEscalationApiUrl(_configuration);
            var requestUrl = $"{baseEscalationUrl}?requester_email={Uri.EscapeDataString(email)}&page={safePage}&size={safeSize}";

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(GetBackendTimeoutSeconds()));

            var client = _httpClientFactory.CreateClient("JavaCore");
            using var response = await client.GetAsync(requestUrl, timeoutCts.Token);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Failed to fetch user escalations for App Home (Status: {StatusCode}).",
                    (int)response.StatusCode);

                var errorView = SlackMessageFormatter.BuildAppHomeView(
                    title,
                    subtitle,
                    refreshText,
                    emptyText,
                    null,
                    GetLocalized("AppHomeLoadFailed", "Unable to load your escalations right now. Please try refreshing."));
                await _slackApiClient.PublishHomeViewAsync(userId, errorView);
                return;
            }

            var pageData = await response.Content.ReadFromJsonAsync<UserEscalationsPage>(timeoutCts.Token);
            var view = SlackMessageFormatter.BuildAppHomeView(
                title,
                subtitle,
                refreshText,
                emptyText,
                pageData);

            await _slackApiClient.PublishHomeViewAsync(userId, view);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            _logger.LogWarning(ex, "Error while publishing Slack App Home view for user {UserId}.", userId);
            var errorView = SlackMessageFormatter.BuildAppHomeView(
                title,
                subtitle,
                refreshText,
                emptyText,
                null,
                GetLocalized("AppHomeLoadFailed", "Unable to load your escalations right now. Please try refreshing."));
            await _slackApiClient.PublishHomeViewAsync(userId, errorView);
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
