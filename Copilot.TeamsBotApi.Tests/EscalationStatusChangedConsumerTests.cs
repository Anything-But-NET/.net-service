using System.Text.Json;
using Copilot.Contracts;
using Copilot.TeamsBotApi.Consumers;
using Copilot.TeamsBotApi.Resources;
using Copilot.TeamsBotApi.Services;
using MassTransit;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Copilot.TeamsBotApi.Tests;

public class EscalationStatusChangedConsumerTests
{
    private static Dictionary<string, JsonElement> SlackMetadata(
        string channelId = "C012AB3CD",
        string messageTs = "1733076000.000100")
    {
        return new Dictionary<string, JsonElement>
        {
            ["channel_id"] = JsonSerializer.SerializeToElement(channelId),
            ["message_ts"] = JsonSerializer.SerializeToElement(messageTs),
            ["slack_user_id"] = JsonSerializer.SerializeToElement("U012AB3CD")
        };
    }

    private static EscalationStatusChangedConsumer CreateConsumer(Mock<ISlackApiClient> slackMock)
    {
        var localizerMock = new Mock<IStringLocalizer<BotMessages>>();
        localizerMock.Setup(l => l[It.IsAny<string>()])
            .Returns((string key) => key switch
            {
                "EscalationStatusUpdated" => new LocalizedString(key, "Escalation {0} status updated: {1}"),
                "EscalationResolvedThread" => new LocalizedString(key, "An expert has responded to your escalation:"),
                "EscalationCancelledThread" => new LocalizedString(key, "This escalation was cancelled."),
                _ => new LocalizedString(key, key)
            });

        return new EscalationStatusChangedConsumer(
            slackMock.Object,
            localizerMock.Object,
            NullLogger<EscalationStatusChangedConsumer>.Instance);
    }

    private static ConsumeContext<EscalationStatusChangedEvent> MockContext(EscalationStatusChangedEvent evt)
    {
        var ctx = new Mock<ConsumeContext<EscalationStatusChangedEvent>>();
        ctx.SetupGet(c => c.Message).Returns(evt);
        return ctx.Object;
    }

    [Fact]
    public async Task Consume_InProgressTransition_UpdatesOriginalMessageWithoutThreadReply()
    {
        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.UpdateMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object[]?>()))
            .ReturnsAsync(true);

        var consumer = CreateConsumer(slackMock);
        var evt = new EscalationStatusChangedEvent
        {
            EscalationId = "esc-1",
            QueryId = "req-1",
            PreviousStatus = "PENDING",
            Status = "IN_PROGRESS",
            RequesterEmail = "user@company.com",
            Metadata = SlackMetadata(),
            OccurredAt = "2026-12-01T18:00:00Z"
        };

        await consumer.Consume(MockContext(evt));

        slackMock.Verify(s => s.UpdateMessageAsync(
            "C012AB3CD",
            "1733076000.000100",
            It.Is<string>(t => t.Contains("IN_PROGRESS")),
            It.Is<object[]?>(b => b != null && b.Length == 1)), Times.Once);

        slackMock.Verify(s => s.PostMessageAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<object[]?>(),
            It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task Consume_ResolvedTransition_UpdatesMessageAndPostsThreadReplyWithResolution()
    {
        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.UpdateMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object[]?>()))
            .ReturnsAsync(true);
        slackMock.Setup(s => s.PostMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object[]?>(), It.IsAny<string?>()))
            .ReturnsAsync("1733076100.000200");

        var consumer = CreateConsumer(slackMock);
        var evt = new EscalationStatusChangedEvent
        {
            EscalationId = "esc-2",
            QueryId = "req-2",
            PreviousStatus = "IN_PROGRESS",
            Status = "RESOLVED",
            ResolutionText = "Please submit the form in SharePoint.",
            RequesterEmail = "user@company.com",
            Metadata = SlackMetadata(),
            OccurredAt = "2026-12-01T18:05:00Z"
        };

        await consumer.Consume(MockContext(evt));

        slackMock.Verify(s => s.UpdateMessageAsync(
            "C012AB3CD",
            "1733076000.000100",
            It.Is<string>(t => t.Contains("RESOLVED")),
            It.Is<object[]?>(b => b != null && b.Length == 2)), Times.Once);

        slackMock.Verify(s => s.PostMessageAsync(
            "C012AB3CD",
            It.Is<string>(t => t.Contains("Please submit the form in SharePoint.")),
            null,
            "1733076000.000100"), Times.Once);
    }

    [Fact]
    public async Task Consume_ResolvedToResolvedEdit_UpdatesMessageWithoutDuplicateThreadReply()
    {
        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.UpdateMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object[]?>()))
            .ReturnsAsync(true);

        var consumer = CreateConsumer(slackMock);
        var evt = new EscalationStatusChangedEvent
        {
            EscalationId = "esc-3",
            QueryId = "req-3",
            PreviousStatus = "RESOLVED",
            Status = "RESOLVED",
            ResolutionText = "Updated answer text.",
            RequesterEmail = "user@company.com",
            Metadata = SlackMetadata(),
            OccurredAt = "2026-12-01T18:10:00Z"
        };

        await consumer.Consume(MockContext(evt));

        slackMock.Verify(s => s.UpdateMessageAsync(
            "C012AB3CD",
            "1733076000.000100",
            It.IsAny<string>(),
            It.IsAny<object[]?>()), Times.Once);

        slackMock.Verify(s => s.PostMessageAsync(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<object[]?>(),
            It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task Consume_CancelledTransition_UpdatesMessageAndPostsThreadNotification()
    {
        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.UpdateMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object[]?>()))
            .ReturnsAsync(true);
        slackMock.Setup(s => s.PostMessageAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object[]?>(), It.IsAny<string?>()))
            .ReturnsAsync("1733076200.000300");

        var consumer = CreateConsumer(slackMock);
        var evt = new EscalationStatusChangedEvent
        {
            EscalationId = "esc-4",
            QueryId = "req-4",
            PreviousStatus = "PENDING",
            Status = "CANCELLED",
            RequesterEmail = "user@company.com",
            Metadata = SlackMetadata(),
            OccurredAt = "2026-12-01T18:15:00Z"
        };

        await consumer.Consume(MockContext(evt));

        slackMock.Verify(s => s.UpdateMessageAsync(
            "C012AB3CD",
            "1733076000.000100",
            It.Is<string>(t => t.Contains("CANCELLED")),
            It.IsAny<object[]?>()), Times.Once);

        slackMock.Verify(s => s.PostMessageAsync(
            "C012AB3CD",
            "This escalation was cancelled.",
            null,
            "1733076000.000100"), Times.Once);
    }

    [Fact]
    public async Task Consume_MissingSlackMetadata_DoesNotCallSlackApi()
    {
        var slackMock = new Mock<ISlackApiClient>(MockBehavior.Strict);
        var consumer = CreateConsumer(slackMock);

        var evt = new EscalationStatusChangedEvent
        {
            EscalationId = "esc-5",
            QueryId = "req-5",
            PreviousStatus = "PENDING",
            Status = "RESOLVED",
            RequesterEmail = "user@company.com",
            Metadata = null,
            OccurredAt = "2026-12-01T18:20:00Z"
        };

        await consumer.Consume(MockContext(evt));

        slackMock.VerifyNoOtherCalls();
    }
}
