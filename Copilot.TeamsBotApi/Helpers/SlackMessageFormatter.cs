using Copilot.Contracts;
using System.Text;
using System.Text.RegularExpressions;

namespace Copilot.TeamsBotApi.Helpers
{
    public static class SlackMessageFormatter
    {
        public const int MaxSlackMessageLength = 3500;
        private const string TruncationSuffix = "\n\n_... (response truncated due to length limits)_";

        private static readonly Regex MarkdownLinkRegex = new(
            @"\[(?<text>[^\]]+)\]\((?<url>[^)]*)\)",
            RegexOptions.Compiled);

        public static string FormatLinksForSlack(string? text, string missingSourceText)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            return MarkdownLinkRegex.Replace(text, match =>
            {
                var linkText = SanitizeSlackText(match.Groups["text"].Value);
                var url = match.Groups["url"].Value.Trim();

                if (string.IsNullOrWhiteSpace(linkText))
                    linkText = missingSourceText;

                if (!string.IsNullOrWhiteSpace(url) && Uri.IsWellFormedUriString(url, UriKind.Absolute))
                {
                    return $"<{url}|{linkText}>";
                }

                return $"{linkText} _({missingSourceText})_";
            });
        }

        public static string BuildFullSlackResponse(
            UserQuestionResponse? response,
            string availableSourcesLabel,
            string missingSourceLabel,
            string noAnswerFallbackText)
        {
            if (response == null || string.IsNullOrWhiteSpace(response.ReplyText))
            {
                return noAnswerFallbackText;
            }

            var formattedReply = FormatLinksForSlack(response.ReplyText.Trim(), missingSourceLabel);
            var builder = new StringBuilder(formattedReply);

            if (response.Citations != null && response.Citations.Count > 0)
            {
                var citationsBuilder = new StringBuilder();
                citationsBuilder.AppendLine($"\n\n*{availableSourcesLabel}*");

                for (int i = 0; i < response.Citations.Count; i++)
                {
                    var citation = response.Citations[i];
                    if (citation == null) continue;

                    var rawTitle = !string.IsNullOrWhiteSpace(citation.Title)
                        ? citation.Title.Trim()
                        : missingSourceLabel;

                    var safeTitle = SanitizeSlackText(rawTitle);

                    if (!string.IsNullOrWhiteSpace(citation.Url) &&
                        Uri.IsWellFormedUriString(citation.Url.Trim(), UriKind.Absolute))
                    {
                        citationsBuilder.AppendLine($"[{i + 1}] <{citation.Url.Trim()}|{safeTitle}>");
                    }
                    else
                    {
                        citationsBuilder.AppendLine($"[{i + 1}] {safeTitle} ({missingSourceLabel})");
                    }
                }

                var citationsBlock = citationsBuilder.ToString().TrimEnd();

                if (builder.Length + citationsBlock.Length > MaxSlackMessageLength)
                {
                    int allowedBodyLength = MaxSlackMessageLength - citationsBlock.Length - TruncationSuffix.Length;
                    if (allowedBodyLength > 100)
                    {
                        var truncatedBody = TruncateSafely(builder.ToString(), allowedBodyLength);
                        return truncatedBody + TruncationSuffix + citationsBlock;
                    }
                }

                builder.Append(citationsBlock);
            }

            var finalMessage = builder.ToString().TrimEnd();
            if (finalMessage.Length > MaxSlackMessageLength)
            {
                return TruncateSafely(finalMessage, MaxSlackMessageLength - TruncationSuffix.Length) + TruncationSuffix;
            }

            return finalMessage;
        }

        public const string EscalationConfirmActionId = "escalation_confirm";
        public const string EscalationDeclineActionId = "escalation_decline";
        public const string AppHomeRefreshActionId = "app_home_refresh";
        public const string AppHomePrevPageActionId = "app_home_prev_page";
        public const string AppHomeNextPageActionId = "app_home_next_page";

        public static string FormatEscalationStatusBadge(string? status)
        {
            return (status ?? string.Empty).ToUpperInvariant() switch
            {
                "PENDING" => ":hourglass_flowing_sand: *PENDING*",
                "IN_PROGRESS" => ":arrows_counterclockwise: *IN_PROGRESS*",
                "RESOLVED" => ":white_check_mark: *RESOLVED*",
                "CLOSED" => ":lock: *CLOSED*",
                "CANCELLED" => ":no_entry_sign: *CANCELLED*",
                _ => $"*{SanitizeSlackText(string.IsNullOrWhiteSpace(status) ? "UNKNOWN" : status.Trim())}*"
            };
        }

        public static object[] BuildEscalationStatusBlocks(
            string escalationId,
            string status,
            string? resolutionText = null)
        {
            var blocks = new List<object>
            {
                new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = $"{FormatEscalationStatusBadge(status)}\n*Reference ID:* `{SanitizeSlackText(escalationId)}`"
                    }
                }
            };

            if (!string.IsNullOrWhiteSpace(resolutionText))
            {
                var safeResolution = TruncateSafely(SanitizeSlackText(resolutionText.Trim()), 2800);
                blocks.Add(new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = $"*Expert response:*\n{safeResolution}"
                    }
                });
            }

            return blocks.ToArray();
        }

        public static object BuildAppHomeView(
            string title,
            string subtitle,
            string refreshButtonText,
            string emptyText,
            UserEscalationsPage? pageData,
            string? errorMessage = null)
        {
            var currentPage = pageData?.Page ?? 0;
            var blocks = new List<object>
            {
                new
                {
                    type = "header",
                    text = new
                    {
                        type = "plain_text",
                        text = title
                    }
                },
                new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = subtitle
                    },
                    accessory = new
                    {
                        type = "button",
                        action_id = AppHomeRefreshActionId,
                        text = new
                        {
                            type = "plain_text",
                            text = refreshButtonText
                        },
                        value = currentPage.ToString()
                    }
                },
                new { type = "divider" }
            };

            if (!string.IsNullOrWhiteSpace(errorMessage))
            {
                blocks.Add(new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = $":warning: {SanitizeSlackText(errorMessage)}"
                    }
                });
                return new { type = "home", blocks };
            }

            if (pageData is null || pageData.Items.Count == 0)
            {
                blocks.Add(new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = emptyText
                    }
                });
                return new { type = "home", blocks };
            }

            foreach (var item in pageData.Items.Take(20))
            {
                var questionPreview = TruncateSafely(
                    SanitizeSlackText(item.QuestionText?.Trim() ?? string.Empty),
                    300);

                var sb = new StringBuilder();
                sb.AppendLine($"{FormatEscalationStatusBadge(item.Status)}  •  `{FormatTimestampForDisplay(item.CreatedAt)}`");
                sb.AppendLine($"*Question:* {questionPreview}");

                if (!string.IsNullOrWhiteSpace(item.ResolutionText))
                {
                    var responsePreview = TruncateSafely(
                        SanitizeSlackText(item.ResolutionText.Trim()),
                        1000);
                    sb.AppendLine($"*Expert response:* {responsePreview}");
                }

                blocks.Add(new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = sb.ToString().TrimEnd()
                    }
                });
                blocks.Add(new { type = "divider" });
            }

            if (pageData.TotalPages > 1)
            {
                var navElements = new List<object>();
                if (pageData.Page > 0)
                {
                    navElements.Add(new
                    {
                        type = "button",
                        action_id = AppHomePrevPageActionId,
                        text = new { type = "plain_text", text = "Previous" },
                        value = (pageData.Page - 1).ToString()
                    });
                }
                if (pageData.Page + 1 < pageData.TotalPages)
                {
                    navElements.Add(new
                    {
                        type = "button",
                        action_id = AppHomeNextPageActionId,
                        text = new { type = "plain_text", text = "Next" },
                        value = (pageData.Page + 1).ToString()
                    });
                }

                blocks.Add(new
                {
                    type = "context",
                    elements = new object[]
                    {
                        new
                        {
                            type = "mrkdwn",
                            text = $"Page {pageData.Page + 1} of {pageData.TotalPages} ({pageData.TotalElements} total)"
                        }
                    }
                });

                if (navElements.Count > 0)
                {
                    blocks.Add(new
                    {
                        type = "actions",
                        elements = navElements.ToArray()
                    });
                }
            }

            return new { type = "home", blocks };
        }

        private static string FormatTimestampForDisplay(string? isoTimestamp)
        {
            if (DateTimeOffset.TryParse(isoTimestamp, out var dto))
            {
                return dto.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'");
            }
            return string.IsNullOrWhiteSpace(isoTimestamp) ? "-" : SanitizeSlackText(isoTimestamp);
        }

        public static object[] BuildEscalationConfirmationBlocks(
            string promptText,
            string confirmButtonText,
            string declineButtonText,
            string actionValue)
        {
            return
            [
                new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = promptText
                    }
                },
                new
                {
                    type = "actions",
                    elements = new object[]
                    {
                        new
                        {
                            type = "button",
                            action_id = EscalationConfirmActionId,
                            style = "primary",
                            text = new
                            {
                                type = "plain_text",
                                text = confirmButtonText
                            },
                            value = actionValue
                        },
                        new
                        {
                            type = "button",
                            action_id = EscalationDeclineActionId,
                            style = "danger",
                            text = new
                            {
                                type = "plain_text",
                                text = declineButtonText
                            },
                            value = actionValue
                        }
                    }
                }
            ];
        }

        private static string SanitizeSlackText(string text)
        {
            return text
                .Replace("|", "¦")
                .Replace("<", "&lt;")
                .Replace(">", "&gt;");
        }

        private static string TruncateSafely(string text, int maxLength)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= maxLength)
                return text;

            var slice = text[..maxLength];

            int lastOpenBracket = slice.LastIndexOf('<');
            int lastCloseBracket = slice.LastIndexOf('>');
            if (lastOpenBracket > lastCloseBracket)
            {
                slice = slice[..lastOpenBracket];
            }

            return slice.TrimEnd();
        }
    }
}
