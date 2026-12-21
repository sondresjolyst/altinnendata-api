using altinnendata_api.Features.Suggestions;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>The refusals every suggest tool shares, so the assistant reads the same rule in the same words.</summary>
    public static class SuggestionToolText
    {
        public const string NothingChanged = "The suggestion changes nothing.";

        public const string ReasonMissing = "Give a reason for the change. The owner reads it before approving.";

        public static readonly string ReasonTooLong = $"The reason is too long (max {ContentSuggestion.MaxReasonLength} characters).";

        /// <summary>The refusal for an item that already has the most pending suggestions, naming it as <paramref name="item"/>, such as "This computer".</summary>
        public static string TooMany(string item) =>
            $"{item} already has {SuggestionService.MaxPendingPerItem} suggestions waiting for the owner. Wait until the owner has handled them.";

        /// <summary>The trimmed reason, or the refusal for a missing or too long one.</summary>
        public static (string? Reason, string? Error) CheckReason(string? reason)
        {
            if (string.IsNullOrWhiteSpace(reason)) return (null, ReasonMissing);
            reason = reason.Trim();
            return reason.Length > ContentSuggestion.MaxReasonLength ? (null, ReasonTooLong) : (reason, null);
        }
    }
}
