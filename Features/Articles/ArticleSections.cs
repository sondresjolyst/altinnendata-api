using System.Text.Json;

namespace altinnendata_api.Features.Articles
{
    /// <summary>
    /// One problem in an article body. <c>Path</c> names the section field in the API's key style, such as
    /// <c>Sections[3].Alt</c>, or <c>Sections</c> for the body as a whole.
    /// </summary>
    public record ArticleSectionError(string Path, string Message);

    /// <summary>The outcome of checking an article body. <c>ImageIds</c> are the distinct image ids in order.</summary>
    public record ArticleSectionsResult(bool IsValid, IReadOnlyList<ArticleSectionError> Errors, IReadOnlyList<string> ImageIds);

    /// <summary>
    /// Checks the sections JSON the web editor sends. It fails closed:
    /// anything outside the known shape is an error and nothing is thrown on bad input.
    /// </summary>
    public static class ArticleSections
    {
        public const int MaxSections = 50;
        public const int MaxId = 64;
        public const int MaxImageId = 32;
        public const int MaxHeading = 200;
        public const int MaxBody = 20000;
        public const int MaxAlt = 200;
        public const int MaxCaption = 300;
        public const int MaxImageText = 20000;

        private static readonly HashSet<string> TextFields = ["id", "type", "visible", "heading", "body"];

        private static readonly HashSet<string> ImageFields =
            ["id", "type", "visible", "imageId", "alt", "caption", "layout", "text"];

        private static readonly HashSet<string> Layouts =
            ["standard", "full", "left", "right", "overlay", "overlayFull"];

        /// <summary>The key of the body as a whole. A section is <c>Sections[i]</c> and its fields <c>Sections[i].Name</c>.</summary>
        public const string RootPath = "Sections";

        public static ArticleSectionsResult Parse(string json)
        {
            var errors = new List<ArticleSectionError>();
            var imageIds = new List<string>();

            try
            {
                using var doc = JsonDocument.Parse(json ?? "", new JsonDocumentOptions { AllowDuplicateProperties = false });
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Array)
                {
                    errors.Add(new(RootPath, "sections must be an array"));
                }
                else if (root.GetArrayLength() > MaxSections)
                {
                    errors.Add(new(RootPath, $"sections must have at most {MaxSections} items"));
                }
                else
                {
                    var index = 0;
                    foreach (var section in root.EnumerateArray())
                    {
                        CheckSection(section, index, errors, imageIds);
                        index++;
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
            {
                errors.Add(new(RootPath, "sections is not valid JSON"));
            }

            return new ArticleSectionsResult(errors.Count == 0, errors, errors.Count == 0 ? imageIds : []);
        }

        private static void CheckSection(JsonElement section, int index, List<ArticleSectionError> errors, List<string> imageIds)
        {
            var at = $"sections[{index}]";
            var path = $"{RootPath}[{index}]";

            if (section.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new(path, $"{at} must be an object"));
                return;
            }

            var type = section.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (type is not ("text" or "image"))
            {
                errors.Add(new(Field(path, "type"), $"{at}.type must be text or image"));
                return;
            }

            var allowed = type == "text" ? TextFields : ImageFields;
            foreach (var property in section.EnumerateObject())
            {
                if (!allowed.Contains(property.Name))
                    errors.Add(new(Field(path, property.Name), $"{at}.{property.Name} is not allowed on a {type} section"));
            }

            RequiredString(section, "id", MaxId, at, path, errors);
            if (!section.TryGetProperty("visible", out var visible) || visible.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                errors.Add(new(Field(path, "visible"), $"{at}.visible must be true or false"));

            if (type == "text")
            {
                OptionalString(section, "heading", MaxHeading, at, path, errors);
                OptionalString(section, "body", MaxBody, at, path, errors);
                return;
            }

            var imageId = RequiredString(section, "imageId", MaxImageId, at, path, errors);
            if (imageId is not null && !imageIds.Contains(imageId))
                imageIds.Add(imageId);

            var alt = RequiredString(section, "alt", MaxAlt, at, path, errors);
            if (alt is not null && string.IsNullOrWhiteSpace(alt))
                errors.Add(new(Field(path, "alt"), $"{at}.alt is required"));

            OptionalString(section, "caption", MaxCaption, at, path, errors);
            OptionalString(section, "text", MaxImageText, at, path, errors);

            var layout = section.TryGetProperty("layout", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
            if (layout is null || !Layouts.Contains(layout))
                errors.Add(new(Field(path, "layout"), $"{at}.layout must be one of {string.Join(", ", Layouts.Order())}"));
        }

        /// <summary>A string that must be present and not empty. Returns the value when it is a valid string.</summary>
        private static string? RequiredString(JsonElement section, string name, int max, string at, string path, List<ArticleSectionError> errors)
        {
            if (!section.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                errors.Add(new(Field(path, name), $"{at}.{name} is required"));
                return null;
            }

            if (value.ValueKind != JsonValueKind.String)
            {
                errors.Add(new(Field(path, name), $"{at}.{name} must be a string"));
                return null;
            }

            var text = value.GetString()!;
            if (text.Length == 0)
            {
                errors.Add(new(Field(path, name), $"{at}.{name} is required"));
                return null;
            }

            if (text.Length > max)
            {
                errors.Add(new(Field(path, name), $"{at}.{name} must be at most {max} characters"));
                return null;
            }

            return text;
        }

        /// <summary>A string that may be absent, null or empty.</summary>
        private static void OptionalString(JsonElement section, string name, int max, string at, string path, List<ArticleSectionError> errors)
        {
            if (!section.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
                return;

            if (value.ValueKind != JsonValueKind.String)
                errors.Add(new(Field(path, name), $"{at}.{name} must be a string"));
            else if (value.GetString()!.Length > max)
                errors.Add(new(Field(path, name), $"{at}.{name} must be at most {max} characters"));
        }

        /// <summary>The key of a section field, with the JSON name in the PascalCase the API's other keys use.</summary>
        private static string Field(string path, string name) =>
            name.Length == 0 ? path : $"{path}.{char.ToUpperInvariant(name[0])}{name[1..]}";
    }
}
