using System.Security.Claims;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Infrastructure;

namespace altinnendata_api.Features.Articles
{
    /// <summary>Admin create, update and delete for articles. The work is in <see cref="ArticleService"/>.</summary>
    public static class ArticleCommands
    {
        public static async Task<IResult> Create(ArticleInput input, ArticleService articles, ClaimsPrincipal user, CancellationToken ct) =>
            (await articles.CreateAsync(input, ChangeSource.FromAdmin(user), ct))
                .ToHttp(created => TypedResults.Created($"/api/articles/{created.Id}/edit", created));

        public static async Task<IResult> Update(int id, ArticleInput input, ArticleService articles, ClaimsPrincipal user, CancellationToken ct) =>
            (await articles.UpdateAsync(id, input, ChangeSource.FromAdmin(user), requireUnpublished: false, ct))
                .ToHttp(updated => TypedResults.Ok(updated));

        public static async Task<IResult> Delete(int id, ArticleService articles, ClaimsPrincipal user, CancellationToken ct) =>
            (await articles.DeleteAsync(id, ChangeSource.FromAdmin(user), ct))
                .ToHttp(_ => TypedResults.NoContent());

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/articles").RequireAuthorization(Policies.Admin);
                group.MapPost("", Create).WithValidation<ArticleInput>();
                group.MapPut("{id:int}", Update).WithValidation<ArticleInput>();
                group.MapDelete("{id:int}", Delete);
            }
        }
    }
}
