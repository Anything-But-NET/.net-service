using System.Text.Json;
using Copilot.Contracts;
using Copilot.TeamsBotApi.Helpers;
using Copilot.TeamsBotApi.Resources;
using Copilot.TeamsBotApi.Services;
using MassTransit;
using Microsoft.Extensions.Localization;

namespace Copilot.TeamsBotApi.Consumers;

public sealed class EscalationStatusChangedConsumer : IConsumer<EscalationStatusChangedEvent>
{
    private readonly ISlackApiClient _slackApiClient;
    private readonly IStringLocalizer<BotMessages> _localizer;
    private readonly ILogger<EscalationStatusChangedConsumer> _logger;

    public EscalationStatusChangedConsumer(
        ISlackApiClient slackApiClient,
        IStringLocalizer<BotMessages> localizer,
        ILogger<EscalationStatusChangedConsumer> logger)
    {
        _slackApiClient = slackApiClient;
        _localizer = localizer;
        _logger = logger;
    }

    public async Task Consume(ConsumeContext<EscalationStatusChangedEvent> context)
    {
        var message = context.Message;
        var channelId = ExtractStringMetadata(message.Metadata, "channel_id");
        var messageTs = ExtractStringMetadata(message.Metadata, "message_ts");

        if (string.IsNullOrWhiteSpace(channelId) || string.IsNullOrWhiteSpace(messageTs))
        {
            _logger.LogDebug(
                "[{QueryId}] Ignoring EscalationStatusChangedEvent {EscalationId}: missing channel_id or message_ts in metadata.",
                message.QueryId,
                message.EscalationId);
            return;
        }

        var statusUpdatedTemplate = GetLocalized("EscalationStatusUpdated", "Escalation {0} status updated: {1}");
        var summaryText = string.Format(statusUpdatedTemplate, message.EscalationId, message.Status);
        var blocks = SlackMessageFormatter.BuildEscalationStatusBlocks(
            message.EscalationId,
            message.Status,
            message.ResolutionText);

        var updated = await _slackApiClient.UpdateMessageAsync(channelId, messageTs, summaryText, blocks);
        if (!updated)
        {
            throw new InvalidOperationException(
                $"Failed to update Slack escalation status message (escalation_id={message.EscalationId}, channel={channelId}).");
        }

        var isTransitionToTerminalNotification =
            !string.Equals(message.PreviousStatus, message.Status, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(message.Status, "RESOLVED", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(message.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase));

        if (isTransitionToTerminalNotification)
        {
            var threadText = BuildThreadNotificationText(message);
            var postedTs = await _slackApiClient.PostMessageAsync(channelId, threadText, threadTs: messageTs);
            if (string.IsNullOrWhiteSpace(postedTs))
            {
                throw new InvalidOperationException(
                    $"Failed to post Slack escalation thread notification (escalation_id={message.EscalationId}, channel={channelId}).");
            }
        }
    }

    private string BuildThreadNotificationText(EscalationStatusChangedEvent message)
    {
        if (string.Equals(message.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
        {
            return GetLocalized("EscalationCancelledThread", "Escalation cancelled.");
        }

        var header = GetLocalized("EscalationResolvedThread", "Expert response recorded:");
        return SlackMessageFormatter.FormatEscalationThreadReply(header, message.ResolutionText);
    }

    private string GetLocalized(string key, string fallback)
    {
        var localized = _localizer[key];
        return localized.ResourceNotFound ? fallback : localized.Value;
    }

    private static string? ExtractStringMetadata(Dictionary<string, JsonElement>? metadata, string key)
    {
        if (metadata is null || !metadata.TryGetValue(key, out var element))
        {
            return null;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }
}
