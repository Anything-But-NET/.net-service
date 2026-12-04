using System.Text.Json;
using System.Text.Json.Serialization;

namespace Copilot.Contracts
{
    public class CreateEscalationRequest
    {
        [JsonPropertyName("query_id")]
        public string QueryId { get; set; } = string.Empty;

        [JsonPropertyName("metadata")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, object?>? Metadata { get; set; }
    }

    public class EscalationResponse
    {
        [JsonPropertyName("escalation_id")]
        public string EscalationId { get; set; } = string.Empty;

        [JsonPropertyName("query_id")]
        public string QueryId { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; set; } = string.Empty;

        [JsonPropertyName("updated_at")]
        public string UpdatedAt { get; set; } = string.Empty;
    }

    public class EscalationStatusChangedEvent
    {
        [JsonPropertyName("escalation_id")]
        public string EscalationId { get; set; } = string.Empty;

        [JsonPropertyName("query_id")]
        public string QueryId { get; set; } = string.Empty;

        [JsonPropertyName("previous_status")]
        public string PreviousStatus { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;

        [JsonPropertyName("resolution_text")]
        public string? ResolutionText { get; set; }

        [JsonPropertyName("requester_email")]
        public string RequesterEmail { get; set; } = string.Empty;

        [JsonPropertyName("metadata")]
        public Dictionary<string, JsonElement>? Metadata { get; set; }

        [JsonPropertyName("occurred_at")]
        public string OccurredAt { get; set; } = string.Empty;
    }

    public class UserEscalationItem
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("query_id")]
        public string QueryId { get; set; } = string.Empty;

        [JsonPropertyName("question_text")]
        public string QuestionText { get; set; } = string.Empty;

        [JsonPropertyName("status")]
        public string Status { get; set; } = string.Empty;

        [JsonPropertyName("resolution_text")]
        public string? ResolutionText { get; set; }

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; set; } = string.Empty;

        [JsonPropertyName("updated_at")]
        public string UpdatedAt { get; set; } = string.Empty;

        [JsonPropertyName("resolved_at")]
        public string? ResolvedAt { get; set; }
    }

    public class UserEscalationsPage
    {
        [JsonPropertyName("items")]
        public List<UserEscalationItem> Items { get; set; } = new();

        [JsonPropertyName("page")]
        public int Page { get; set; }

        [JsonPropertyName("size")]
        public int Size { get; set; }

        [JsonPropertyName("total_elements")]
        public long TotalElements { get; set; }

        [JsonPropertyName("total_pages")]
        public int TotalPages { get; set; }
    }
}
