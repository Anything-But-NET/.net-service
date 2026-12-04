using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using Copilot.Contracts;
using Copilot.TeamsBotApi.Controllers;
using Copilot.TeamsBotApi.Helpers;
using Copilot.TeamsBotApi.Resources;
using Copilot.TeamsBotApi.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Moq.Protected;

namespace Copilot.TeamsBotApi.Tests;

public class SlackAppHomeTests
{
    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static IStringLocalizer<BotMessages> CreateLocalizer()
    {
        var mock = new Mock<IStringLocalizer<BotMessages>>();
        mock.Setup(l => l[It.IsAny<string>()])
            .Returns((string key) => new LocalizedString(key, key));
        return mock.Object;
    }

    private static IConfiguration CreateConfig() =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Slack:BotToken"] = "xoxb-test-token",
                ["JavaCore:ChatApiUrl"] = "http://java-service:8080/api/v1/chat/question",
                ["JavaCore:EscalationApiUrl"] = "http://java-service:8080/api/v1/chat/escalations"
            })
            .Build();

    [Fact]
    public async Task SlackApiClient_PostMessageWithThreadTsAndPublishHomeView_SendExpectedPayloads()
    {
        var requests = new ConcurrentQueue<(string Url, string Body)>();
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage req, CancellationToken ct) =>
            {
                var body = req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct);
                requests.Enqueue((req.RequestUri!.ToString(), body));
                return Json("{\"ok\":true,\"ts\":\"1733076000.000500\"}");
            });

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handlerMock.Object));

        var client = new SlackApiClient(factoryMock.Object, CreateConfig(), NullLogger<SlackApiClient>.Instance);

        var ts = await client.PostMessageAsync("C012", "Thread reply", threadTs: "1733076000.000100");
        Assert.Equal("1733076000.000500", ts);

        var published = await client.PublishHomeViewAsync("U012", new { type = "home", blocks = Array.Empty<object>() });
        Assert.True(published);

        var recorded = requests.ToArray();
        Assert.Equal(2, recorded.Length);

        Assert.Equal("https://slack.com/api/chat.postMessage", recorded[0].Url);
        using (var doc = JsonDocument.Parse(recorded[0].Body))
        {
            Assert.Equal("C012", doc.RootElement.GetProperty("channel").GetString());
            Assert.Equal("Thread reply", doc.RootElement.GetProperty("text").GetString());
            Assert.Equal("1733076000.000100", doc.RootElement.GetProperty("thread_ts").GetString());
        }

        Assert.Equal("https://slack.com/api/views.publish", recorded[1].Url);
        using (var doc = JsonDocument.Parse(recorded[1].Body))
        {
            Assert.Equal("U012", doc.RootElement.GetProperty("user_id").GetString());
            Assert.Equal("home", doc.RootElement.GetProperty("view").GetProperty("type").GetString());
        }
    }

    [Fact]
    public async Task SlackAppHomeService_PublishesPaginatedEscalationsView()
    {
        var requests = new ConcurrentQueue<(string Url, string Body)>();
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage req, CancellationToken ct) =>
            {
                var url = req.RequestUri!.ToString();
                var body = req.Content is null ? string.Empty : await req.Content.ReadAsStringAsync(ct);
                requests.Enqueue((url, body));

                if (url.Contains("users.info"))
                {
                    return Json("{\"ok\":true,\"user\":{\"profile\":{\"email\":\"oleh.pona@company.com\"}}}");
                }

                if (url.Contains("/api/v1/chat/escalations"))
                {
                    var page = new UserEscalationsPage
                    {
                        Page = 0,
                        Size = 20,
                        TotalElements = 2,
                        TotalPages = 1,
                        Items =
                        [
                            new UserEscalationItem
                            {
                                Id = "esc-1",
                                QueryId = "req-1",
                                QuestionText = "How to get internet compensation?",
                                Status = "RESOLVED",
                                ResolutionText = "Submit the form on SharePoint.",
                                CreatedAt = "2026-12-01T18:00:00Z",
                                UpdatedAt = "2026-12-01T18:10:00Z",
                                ResolvedAt = "2026-12-01T18:10:00Z"
                            },
                            new UserEscalationItem
                            {
                                Id = "esc-2",
                                QueryId = "req-2",
                                QuestionText = "How to request VPN?",
                                Status = "PENDING",
                                ResolutionText = null,
                                CreatedAt = "2026-12-01T17:00:00Z",
                                UpdatedAt = "2026-12-01T17:00:00Z",
                                ResolvedAt = null
                            }
                        ]
                    };
                    return Json(JsonSerializer.Serialize(page));
                }

                return Json("{\"ok\":true}");
            });

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handlerMock.Object));

        var config = CreateConfig();
        var slackClient = new SlackApiClient(factoryMock.Object, config, NullLogger<SlackApiClient>.Instance);
        var service = new SlackAppHomeService(
            slackClient,
            factoryMock.Object,
            config,
            CreateLocalizer(),
            NullLogger<SlackAppHomeService>.Instance);

        await service.PublishHomeTabAsync("U012AB3CD", page: 0, size: 5, status: "RESOLVED");

        var recorded = requests.ToArray();
        Assert.Contains(recorded, r =>
            r.Url == "http://java-service:8080/api/v1/chat/escalations?requester_email=oleh.pona%40company.com&page=0&size=5&status=RESOLVED");

        var publishCall = recorded.Single(r => r.Url == "https://slack.com/api/views.publish");
        using var doc = JsonDocument.Parse(publishCall.Body);
        Assert.Equal("U012AB3CD", doc.RootElement.GetProperty("user_id").GetString());
        var viewJson = doc.RootElement.GetProperty("view").GetRawText();
        Assert.Contains("How to get internet compensation?", viewJson);
        Assert.Contains("Submit the form on SharePoint.", viewJson);
        Assert.Contains(SlackMessageFormatter.AppHomeRefreshActionId, viewJson);
        Assert.Contains(SlackMessageFormatter.AppHomeStatusFilterActionId, viewJson);
        Assert.Contains(SlackMessageFormatter.AppHomePageSizeActionId, viewJson);
    }

    [Fact]
    public async Task SlackAppHomeService_WhenBackendFails_StillPublishesErrorHomeView()
    {
        var publishedViews = new ConcurrentQueue<string>();
        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.GetUserEmailAsync("U012")).ReturnsAsync("user@company.com");
        slackMock.Setup(s => s.PublishHomeViewAsync("U012", It.IsAny<object>()))
            .Callback<string, object>((_, v) => publishedViews.Enqueue(JsonSerializer.Serialize(v)))
            .ReturnsAsync(true);

        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handlerMock.Object));

        var service = new SlackAppHomeService(
            slackMock.Object,
            factoryMock.Object,
            CreateConfig(),
            CreateLocalizer(),
            NullLogger<SlackAppHomeService>.Instance);

        await service.PublishHomeTabAsync("U012");

        Assert.Single(publishedViews);
        Assert.Contains("AppHomeLoadFailed", publishedViews.First());
    }

    [Fact]
    public async Task SlackController_AppHomeOpened_TriggersPublishOnlyForHomeTab()
    {
        var appHomeMock = new Mock<ISlackAppHomeService>();
        appHomeMock.Setup(s => s.PublishHomeTabAsync("U012AB3CD", 0, 5, null, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var factoryMock = new Mock<IHttpClientFactory>();
        var controller = new SlackController(
            NullLogger<SlackController>.Instance,
            factoryMock.Object,
            CreateConfig(),
            CreateLocalizer(),
            new Mock<ISlackApiClient>().Object,
            appHomeMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var homePayload = JsonDocument.Parse(
            "{\"type\":\"event_callback\",\"event\":{\"type\":\"app_home_opened\",\"user\":\"U012AB3CD\",\"tab\":\"home\"}}")
            .RootElement;

        var result = controller.ReceiveEvent(homePayload);
        Assert.IsType<OkResult>(result);
        await Task.Delay(50);

        appHomeMock.Verify(s => s.PublishHomeTabAsync("U012AB3CD", 0, 5, null, It.IsAny<CancellationToken>()), Times.Once);

        var messagesPayload = JsonDocument.Parse(
            "{\"type\":\"event_callback\",\"event\":{\"type\":\"app_home_opened\",\"user\":\"U012AB3CD\",\"tab\":\"messages\"}}")
            .RootElement;

        var msgResult = controller.ReceiveEvent(messagesPayload);
        Assert.IsType<OkResult>(msgResult);
        await Task.Delay(50);

        appHomeMock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task SlackInteractionsController_AppHomeControls_PreservePageSizeAndStatusFilter()
    {
        var appHomeMock = new Mock<ISlackAppHomeService>();
        appHomeMock.Setup(s => s.PublishHomeTabAsync(
                It.IsAny<string>(),
                It.IsAny<int>(),
                It.IsAny<int>(),
                It.IsAny<string?>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var factoryMock = new Mock<IHttpClientFactory>();
        var controller = new SlackInteractionsController(
            NullLogger<SlackInteractionsController>.Instance,
            factoryMock.Object,
            CreateConfig(),
            CreateLocalizer(),
            new Mock<ISlackApiClient>().Object,
            appHomeMock.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        var filterPayload = JsonSerializer.Serialize(new
        {
            type = "block_actions",
            user = new { id = "U012AB3CD" },
            actions = new[]
            {
                new
                {
                    action_id = SlackMessageFormatter.AppHomeStatusFilterActionId,
                    selected_option = new { value = "0|10|RESOLVED" }
                }
            }
        });

        Assert.IsType<OkResult>(controller.ReceiveInteraction(filterPayload));
        await Task.Delay(50);
        appHomeMock.Verify(s => s.PublishHomeTabAsync("U012AB3CD", 0, 10, "RESOLVED", It.IsAny<CancellationToken>()), Times.Once);

        var nextPagePayload = JsonSerializer.Serialize(new
        {
            type = "block_actions",
            user = new { id = "U012AB3CD" },
            actions = new[]
            {
                new
                {
                    action_id = SlackMessageFormatter.AppHomeNextPageActionId,
                    value = "2|10|RESOLVED"
                }
            }
        });

        Assert.IsType<OkResult>(controller.ReceiveInteraction(nextPagePayload));
        await Task.Delay(50);
        appHomeMock.Verify(s => s.PublishHomeTabAsync("U012AB3CD", 2, 10, "RESOLVED", It.IsAny<CancellationToken>()), Times.Once);

        var refreshPayload = JsonSerializer.Serialize(new
        {
            type = "block_actions",
            user = new { id = "U012AB3CD" },
            actions = new[]
            {
                new
                {
                    action_id = SlackMessageFormatter.AppHomeRefreshActionId,
                    value = "2|10|RESOLVED"
                }
            }
        });

        Assert.IsType<OkResult>(controller.ReceiveInteraction(refreshPayload));
        await Task.Delay(50);
        appHomeMock.Verify(s => s.PublishHomeTabAsync("U012AB3CD", 2, 10, "RESOLVED", It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public void BuildAppHomeView_CollapsesMultilineAndAsterisksAndHandlesBlankQuestions()
    {
        var page = new UserEscalationsPage
        {
            Page = 0,
            Size = 5,
            TotalElements = 2,
            TotalPages = 1,
            Items =
            [
                new UserEscalationItem
                {
                    Id = "esc-m1",
                    QueryId = "req-m1",
                    QuestionText = "Line 1 *important*\nLine 2\r\nLine 3",
                    Status = "PENDING",
                    CreatedAt = "2026-12-01T18:00:00Z",
                    UpdatedAt = "2026-12-01T18:00:00Z"
                },
                new UserEscalationItem
                {
                    Id = "esc-m2",
                    QueryId = "req-m2",
                    QuestionText = "   ",
                    Status = "IN_PROGRESS",
                    CreatedAt = "2026-12-01T17:00:00Z",
                    UpdatedAt = "2026-12-01T17:00:00Z"
                }
            ]
        };

        var view = SlackMessageFormatter.BuildAppHomeView("Escalation Ledger", "Sub", "Refresh", "Empty", page);
        var json = JsonSerializer.Serialize(view);
        using var doc = JsonDocument.Parse(json);
        var blocks = doc.RootElement.GetProperty("blocks");

        // Header(0), Context(1), Toolbar(2), Divider(3), Card1(4), Divider(5), Card2(6)
        var card1Text = blocks[4].GetProperty("text").GetProperty("text").GetString()!;
        Assert.Contains("*Line 1 ∗important∗ Line 2 Line 3*", card1Text);

        var card2Text = blocks[6].GetProperty("text").GetProperty("text").GetString()!;
        Assert.Contains("_(No question text)_", card2Text);
        Assert.DoesNotContain("**", card2Text);
    }

    [Fact]
    public async Task SlackAppHomeService_NormalizesInvalidSizeAndStatusBeforeRequestingCore()
    {
        var requestedUrls = new ConcurrentQueue<string>();
        var handlerMock = new Mock<HttpMessageHandler>();
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync((HttpRequestMessage req, CancellationToken _) =>
            {
                requestedUrls.Enqueue(req.RequestUri!.ToString());
                return Json(JsonSerializer.Serialize(new UserEscalationsPage { Page = 0, Size = 5, TotalElements = 0, TotalPages = 0 }));
            });

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(handlerMock.Object));

        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.GetUserEmailAsync("U012")).ReturnsAsync("user@company.com");
        slackMock.Setup(s => s.PublishHomeViewAsync("U012", It.IsAny<object>())).ReturnsAsync(true);

        var service = new SlackAppHomeService(
            slackMock.Object,
            factoryMock.Object,
            CreateConfig(),
            CreateLocalizer(),
            NullLogger<SlackAppHomeService>.Instance);

        await service.PublishHomeTabAsync("U012", page: -3, size: 77, status: "BOGUS_STATUS");

        var url = Assert.Single(requestedUrls);
        Assert.Equal("http://java-service:8080/api/v1/chat/escalations?requester_email=user%40company.com&page=0&size=5", url);
    }

    [Fact]
    public async Task SlackAppHomeService_SwallowsUnexpectedAndFallbackExceptionsWithoutThrowing()
    {
        var slackMock = new Mock<ISlackApiClient>();
        slackMock.Setup(s => s.GetUserEmailAsync("U012"))
            .ThrowsAsync(new InvalidOperationException("Unexpected failure"));
        slackMock.Setup(s => s.PublishHomeViewAsync("U012", It.IsAny<object>()))
            .ThrowsAsync(new InvalidOperationException("Fallback failure"));

        var factoryMock = new Mock<IHttpClientFactory>();
        var service = new SlackAppHomeService(
            slackMock.Object,
            factoryMock.Object,
            CreateConfig(),
            CreateLocalizer(),
            NullLogger<SlackAppHomeService>.Instance);

        var ex = await Record.ExceptionAsync(() => service.PublishHomeTabAsync("U012"));
        Assert.Null(ex);
    }
}
