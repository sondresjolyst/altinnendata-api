using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using ModelContextProtocol.Protocol;
using altinnendata_api.Features.ContentVersions;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>The blocks of one translation as a write tool built them, so an error key can name the block.</summary>
    public sealed record LocaleBlocks(string Locale, IReadOnlyList<string> Kinds);

    /// <summary>Tool results as JSON text, and errors as plain English text with <c>isError</c> set.</summary>
    public static class ToolResults
    {
        public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>The largest result in UTF-8 bytes. A larger one is refused, so it never floods the assistant's context.</summary>
        public const int MaxBytes = 100_000;

        public const string TooLarge = "The result is too large. Ask for a smaller page with limit and offset.";

        public static CallToolResult Ok(object value)
        {
            var json = JsonSerializer.Serialize(value, Json);
            if (Encoding.UTF8.GetByteCount(json) > MaxBytes) return Error(TooLarge);
            return new() { Content = [new TextContentBlock { Text = json }] };
        }

        /// <summary>A result whose JSON the caller already made and measured.</summary>
        public static CallToolResult Text(string json) => new() { Content = [new TextContentBlock { Text = json }] };

        public static CallToolResult Error(string text) =>
            new() { IsError = true, Content = [new TextContentBlock { Text = text }] };
    }

    /// <summary>Turns a refused or failed content write into a tool error the assistant can act on.</summary>
    public static partial class ToolErrors
    {
        public const string Changed = "The item changed while saving. Read it again and retry.";

        public static CallToolResult From<T>(ServiceResult<T> result, string notFound, IReadOnlyList<LocaleBlocks> blocks)
        {
            if (result.PublishedRefused) return ToolResults.Error(ServiceResult.PublishedMessage);
            if (result.NotFound) return ToolResults.Error(notFound);
            if (result.Conflict != null)
            {
                return ToolResults.Error(result.Conflict.Contains("changed while saving", StringComparison.OrdinalIgnoreCase)
                    ? Changed
                    : result.Conflict);
            }
            if (result.Error != null) return ToolResults.Error(result.Error);

            return Invalid(result.ValidationErrors ?? new Dictionary<string, string[]>(), blocks);
        }

        public const string Generic = "Nothing was saved. Try again, or make the change in admin.";

        /// <summary>One line per message, with the key and the message put in words.</summary>
        public static CallToolResult Invalid(IDictionary<string, string[]> errors, IReadOnlyList<LocaleBlocks> blocks)
        {
            var lines = errors
                .SelectMany(e => e.Value.Select(message => $"- {e.Key}: {Hint(e.Key, message, blocks)}"))
                .ToList();
            return ToolResults.Error(lines.Count == 0
                ? Generic
                : "Nothing was saved. Fix these and try again:\n" + string.Join("\n", lines));
        }

        /// <summary>The message with the key put in words, for example "Norwegian text block 4 is too long (max 20000 characters)".</summary>
        public static string Hint(string key, string message, IReadOnlyList<LocaleBlocks> blocks)
        {
            var match = TranslationKey().Match(key);
            if (!match.Success) return message;

            var index = int.Parse(match.Groups[1].Value);
            var locale = index < blocks.Count ? blocks[index] : null;
            var language = Language(locale?.Locale);
            var field = match.Groups[2].Value;

            if (field != "Sections")
                return $"{language} {Words(field)}: {message}";

            if (!match.Groups[3].Success)
            {
                var most = AtMost().Match(message);
                return most.Success && message.Contains("items", StringComparison.Ordinal)
                    ? $"The {language} text has too many blocks (max {most.Groups[1].Value}). Use fewer ## headings and image lines."
                    : $"{language} text: {message}";
            }

            var block = int.Parse(match.Groups[3].Value);
            var kind = locale != null && block < locale.Kinds.Count ? locale.Kinds[block] : "";
            var name = $"{language} {(kind.Length > 0 ? kind + " " : "")}block {block + 1}";
            var part = match.Groups[4].Success ? match.Groups[4].Value : "";
            var max = AtMost().Match(message);
            if (max.Success)
            {
                var what = part switch
                {
                    "Body" or "" => name,
                    "Alt" => $"{name} alt text",
                    _ => $"{name} {Words(part)}",
                };
                return $"{what} is too long (max {max.Groups[1].Value} characters)";
            }
            return $"{name}: {message}";
        }

        private static string Language(string? locale) => locale switch
        {
            "no" => "Norwegian",
            "en" => "English",
            null => "Translation",
            _ => locale,
        };

        private static string Words(string field) => field.ToLowerInvariant();

        [GeneratedRegex(@"^Translations\[(\d+)\]\.(\w+)(?:\[(\d+)\](?:\.(\w+))?)?$")]
        private static partial Regex TranslationKey();

        [GeneratedRegex(@"at most (\d+)")]
        private static partial Regex AtMost();
    }
}
