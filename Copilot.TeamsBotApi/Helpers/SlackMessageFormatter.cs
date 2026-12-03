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
        public const string AppHomeStatusFilterActionId = "app_home_status_filter";
        public const string AppHomePageSizeActionId = "app_home_page_size";

        private static readonly (string? Value, string Label)[] StatusFilterOptions =
        [
            (null, "All statuses"),
            ("PENDING", "Pending"),
            ("IN_PROGRESS", "In progress"),
            ("RESOLVED", "Resolved"),
            ("CLOSED", "Closed"),
            ("CANCELLED", "Cancelled")
        ];

        private static readonly int[] PageSizeOptions = [5, 10, 20];

        public static string FormatEscalationStatusBadge(string? status)
        {
            return (status ?? string.Empty).ToUpperInvariant() switch
            {
                "PENDING" => "`PENDING`",
                "IN_PROGRESS" => "`IN PROGRESS`",
                "RESOLVED" => "`RESOLVED`",
                "CLOSED" => "`CLOSED`",
                "CANCELLED" => "`CANCELLED`",
                _ => $"`{SanitizeSlackText(string.IsNullOrWhiteSpace(status) ? "UNKNOWN" : status.Trim().ToUpperInvariant())}`"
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
                        text = $"*STATUS*  {FormatEscalationStatusBadge(status)}\n*Reference*  `{SanitizeSlackText(escalationId)}`"
                    }
                }
            };

            if (!string.IsNullOrWhiteSpace(resolutionText))
            {
                var safeResolution = FormatBlockquote(TruncateSafely(SanitizeSlackText(resolutionText.Trim()), 2600));
                blocks.Add(new
                {
                    type = "section",
                    text = new
                    {
                        type = "mrkdwn",
                        text = $"*Expert response*\n{safeResolution}"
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
            string? errorMessage = null,
            string? selectedStatus = null,
            int pageSize = 5)
        {
            var currentPage = pageData?.Page ?? 0;
            var totalElements = pageData?.TotalElements ?? 0;
            var totalPages = Math.Max(1, pageData?.TotalPages ?? 1);
            var normalizedStatus = string.IsNullOrWhiteSpace(selectedStatus) ? null : selectedStatus.Trim().ToUpperInvariant();
            var normalizedSize = PageSizeOptions.Contains(pageSize) ? pageSize : 5;

            var statusLabel = StatusFilterOptions
                .FirstOrDefault(o => string.Equals(o.Value, normalizedStatus, StringComparison.OrdinalIgnoreCase))
                .Label ?? "All statuses";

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
                    type = "context",
                    elements = new object[]
                    {
                        new
                        {
                            type = "mrkdwn",
                            text = $"{SanitizeSlackText(subtitle)}  ·  *{totalElements}* record(s)  ·  Filter: *{statusLabel}*  ·  Page *{currentPage + 1}* of *{totalPages}*"
                        }
                    }
                },
                BuildAppHomeToolbar(currentPage, normalizedSize, normalizedStatus, refreshButtonText),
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
                        text = $"*Unavailable* — {SanitizeSlackText(errorMessage)}"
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
                        text = $"_{SanitizeSlackText(emptyText)}_"
                    }
                });
                return new { type = "home", blocks };
            }

            foreach (var item in pageData.Items.Take(20))
            {
                var questionPreview = TruncateSafely(
                    SanitizeSlackText(item.QuestionText?.Trim() ?? string.Empty),
                    400);

                var sb = new StringBuilder();
                sb.AppendLine($"{FormatEscalationStatusBadge(item.Status)}   `{FormatTimestampForDisplay(item.CreatedAt)}`");
                sb.AppendLine($"*{questionPreview}*");

                if (!string.IsNullOrWhiteSpace(item.ResolutionText))
                {
                    var responsePreview = FormatBlockquote(
                        TruncateSafely(SanitizeSlackText(item.ResolutionText.Trim()), 1200));
                    sb.AppendLine(responsePreview);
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

                var metaParts = new List<string>
                {
                    $"ID `{ShortId(item.Id)}`",
                    $"Query `{SanitizeSlackText(item.QueryId)}`"
                };
                if (!string.IsNullOrWhiteSpace(item.ResolvedAt))
                {
                    metaParts.Add($"Resolved `{FormatTimestampForDisplay(item.ResolvedAt)}`");
                }
                else if (!string.IsNullOrWhiteSpace(item.UpdatedAt))
                {
                    metaParts.Add($"Updated `{FormatTimestampForDisplay(item.UpdatedAt)}`");
                }

                blocks.Add(new
                {
                    type = "context",
                    elements = new object[]
                    {
                        new
                        {
                            type = "mrkdwn",
                            text = string.Join("   ·   ", metaParts)
                        }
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
                        text = new { type = "plain_text", text = "← Previous" },
                        value = EncodeHomeState(pageData.Page - 1, normalizedSize, normalizedStatus)
                    });
                }
                if (pageData.Page + 1 < pageData.TotalPages)
                {
                    navElements.Add(new
                    {
                        type = "button",
                        action_id = AppHomeNextPageActionId,
                        text = new { type = "plain_text", text = "Next →" },
                        value = EncodeHomeState(pageData.Page + 1, normalizedSize, normalizedStatus)
                    });
                }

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

        public static string EncodeHomeState(int page, int size, string? status)
        {
            var statusPart = string.IsNullOrWhiteSpace(status) ? "ALL" : status.Trim().ToUpperInvariant();
            return $"{Math.Max(0, page)}|{Math.Clamp(size, 1, 100)}|{statusPart}";
        }

        public static (int Page, int Size, string? Status) DecodeHomeState(string? raw, int defaultSize = 5)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return (0, defaultSize, null);
            }

            var parts = raw.Split('|');
            var page = parts.Length > 0 && int.TryParse(parts[0], out var p) ? Math.Max(0, p) : 0;
            var size = parts.Length > 1 && int.TryParse(parts[1], out var s) ? Math.Clamp(s, 1, 100) : defaultSize;
            var statusRaw = parts.Length > 2 ? parts[2].Trim().ToUpperInvariant() : "ALL";
            var status = string.IsNullOrWhiteSpace(statusRaw) || statusRaw == "ALL" ? null : statusRaw;
            return (page, size, status);
        }

        private static object BuildAppHomeToolbar(
            int currentPage,
            int pageSize,
            string? selectedStatus,
            string refreshButtonText)
        {
            var statusOptions = StatusFilterOptions
                .Select(o => new
                {
                    text = new { type = "plain_text", text = o.Label },
                    value = EncodeHomeState(0, pageSize, o.Value)
                })
                .ToArray();

            var initialStatusOption = statusOptions.FirstOrDefault(o =>
                string.Equals(
                    DecodeHomeState(o.value, pageSize).Status,
                    selectedStatus,
                    StringComparison.OrdinalIgnoreCase)) ?? statusOptions[0];

            var sizeOptions = PageSizeOptions
                .Select(sz => new
                {
                    text = new { type = "plain_text", text = $"{sz} per page" },
                    value = EncodeHomeState(0, sz, selectedStatus)
                })
                .ToArray();

            var initialSizeOption = sizeOptions.FirstOrDefault(o =>
                DecodeHomeState(o.value, pageSize).Size == pageSize) ?? sizeOptions[0];

            return new
            {
                type = "actions",
                elements = new object[]
                {
                    new
                    {
                        type = "static_select",
                        action_id = AppHomeStatusFilterActionId,
                        placeholder = new { type = "plain_text", text = "Filter status" },
                        initial_option = initialStatusOption,
                        options = statusOptions
                    },
                    new
                    {
                        type = "static_select",
                        action_id = AppHomePageSizeActionId,
                        placeholder = new { type = "plain_text", text = "Page size" },
                        initial_option = initialSizeOption,
                        options = sizeOptions
                    },
                    new
                    {
                        type = "button",
                        action_id = AppHomeRefreshActionId,
                        text = new
                        {
                            type = "plain_text",
                            text = refreshButtonText
                        },
                        value = EncodeHomeState(currentPage, pageSize, selectedStatus)
                    }
                }
            };
        }

        private static string FormatBlockquote(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;

            var lines = text.Replace("\r\n", "\n").Split('\n');
            return string.Join("\n", lines.Select(line => $"> {line}"));
        }

        private static string ShortId(string? id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return "-";
            var trimmed = id.Trim();
            return trimmed.Length <= 8 ? trimmed : $"{trimmed[..8]}…";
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
