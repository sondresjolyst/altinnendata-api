using System.Security.Claims;
using altinnendata_api.Constants;
using altinnendata_api.Features.Shop;
using altinnendata_api.Infrastructure;

namespace altinnendata_api.Features.Suggestions
{
    /// <summary>The admin endpoints for suggestions of every kind of item. The work is in <see cref="SuggestionService"/>.</summary>
    public static class SuggestionEndpoints
    {
        public static async Task<IResult> List(SuggestionService suggestions, CancellationToken ct, string? status = null, string? type = null)
        {
            if (status != null && !SuggestionService.Statuses.Contains(status))
                return TypedResults.Problem($"Unknown status. Use one of: {string.Join(", ", SuggestionService.Statuses)}.",
                    statusCode: StatusCodes.Status400BadRequest);
            if (type != null && !SuggestionService.Types.Contains(type))
                return TypedResults.Problem(SuggestionService.UnknownTypeMessage, statusCode: StatusCodes.Status400BadRequest);
            return TypedResults.Ok(await suggestions.ListAsync(status, type, ct));
        }

        public static async Task<IResult> Count(SuggestionService suggestions, CancellationToken ct) =>
            TypedResults.Ok(new SuggestionCountDto(await suggestions.CountPendingAsync(ct)));

        public static async Task<IResult> Get(int id, SuggestionService suggestions, CancellationToken ct) =>
            await suggestions.GetAsync(id, ct) is { } detail ? TypedResults.Ok(detail) : TypedResults.NotFound();

        public static async Task<IResult> Approve(int id, SuggestionService suggestions, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await suggestions.ApproveAsync(id, user, ct));

        public static async Task<IResult> Reject(int id, SuggestionService suggestions, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await suggestions.RejectAsync(id, user, ct));

        private static IResult ToHttp(SuggestionResult result) => result.Outcome switch
        {
            SuggestionOutcome.Done => TypedResults.Ok(result.Suggestion),
            SuggestionOutcome.NotFound => TypedResults.NotFound(),
            SuggestionOutcome.Decided => ShopProblems.Code(StatusCodes.Status409Conflict, "suggestionDecided", result.Message!),
            SuggestionOutcome.Outdated => ShopProblems.Code(StatusCodes.Status409Conflict, "suggestionOutdated", result.Message!),
            SuggestionOutcome.Busy => ShopProblems.Code(StatusCodes.Status409Conflict, "suggestionBusy", result.Message!),
            SuggestionOutcome.Invalid => TypedResults.ValidationProblem(result.Errors!),
            _ => TypedResults.Problem(result.Message, statusCode: StatusCodes.Status400BadRequest)
        };

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/admin/suggestions").RequireAuthorization(Policies.Admin);
                group.MapGet("", List);
                group.MapGet("count", Count);
                group.MapGet("{id:int}", Get);
                group.MapPost("{id:int}/approve", Approve);
                group.MapPost("{id:int}/reject", Reject);
            }
        }
    }
}
