using altinnendata_api.Features.Shop;

namespace altinnendata_api.Features.ContentVersions
{
    /// <summary>
    /// The outcome of a content write. Exactly one of these is set: <see cref="Value"/> on success,
    /// <see cref="ValidationErrors"/> keyed by field as the validators name them, <see cref="Conflict"/> for a 409,
    /// <see cref="Error"/> for a 400 that is not about one field, <see cref="NotFound"/> or <see cref="PublishedRefused"/>.
    /// </summary>
    public sealed class ServiceResult<T>
    {
        public T? Value { get; private init; }
        public IDictionary<string, string[]>? ValidationErrors { get; private init; }
        public string? Conflict { get; private init; }

        /// <summary>A code the admin form knows for this <see cref="Conflict"/>, sent with the 409. Null for a plain one.</summary>
        public string? ConflictCode { get; private init; }
        public string? Error { get; private init; }
        public bool NotFound { get; private init; }

        /// <summary>The item is published and the caller asked to change unpublished items only. Nothing was written.</summary>
        public bool PublishedRefused { get; private init; }

        public bool Succeeded =>
            ValidationErrors == null && Conflict == null && Error == null && !NotFound && !PublishedRefused;

        public static ServiceResult<T> Ok(T value) => new() { Value = value };
        public static ServiceResult<T> Invalid(IDictionary<string, string[]> errors) => new() { ValidationErrors = errors };
        public static ServiceResult<T> Conflicted(string message, string? code = null) => new() { Conflict = message, ConflictCode = code };
        public static ServiceResult<T> Failed(string message) => new() { Error = message };
        public static ServiceResult<T> Missing() => new() { NotFound = true };
        public static ServiceResult<T> Refused() => new() { PublishedRefused = true };
    }

    public static class ServiceResult
    {
        /// <summary>What a write tool says when it refuses a published item.</summary>
        public const string PublishedMessage = "This item is published. Unpublish it in admin first, or edit it there.";

        /// <summary>The HTTP result for <paramref name="result"/>, with <paramref name="success"/> for the value.</summary>
        public static IResult ToHttp<T>(this ServiceResult<T> result, Func<T, IResult> success)
        {
            if (result.ValidationErrors != null) return TypedResults.ValidationProblem(result.ValidationErrors);
            if (result.NotFound) return TypedResults.NotFound();
            if (result.Conflict != null)
                return result.ConflictCode != null
                    ? ShopProblems.Code(StatusCodes.Status409Conflict, result.ConflictCode, result.Conflict)
                    : TypedResults.Problem(result.Conflict, statusCode: StatusCodes.Status409Conflict);
            if (result.Error != null) return TypedResults.Problem(result.Error, statusCode: StatusCodes.Status400BadRequest);
            if (result.PublishedRefused) return TypedResults.Problem(PublishedMessage, statusCode: StatusCodes.Status409Conflict);
            return success(result.Value!);
        }
    }
}
