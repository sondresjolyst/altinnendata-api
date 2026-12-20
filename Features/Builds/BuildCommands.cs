using System.Security.Claims;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Features.Shop;
using altinnendata_api.Infrastructure;

namespace altinnendata_api.Features.Builds
{
    /// <summary>Admin create, update and delete for PC builds. The work is in <see cref="BuildService"/>.</summary>
    public static class BuildCommands
    {
        public static async Task<IResult> Create(CreateBuildDto dto, BuildService builds, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await builds.CreateAsync(dto, ChangeSource.FromAdmin(user), ct),
                created => TypedResults.Created($"/api/builds/{created.Slug}", created));

        public static async Task<IResult> Update(int id, UpdateBuildDto dto, BuildService builds, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await builds.UpdateAsync(id, _ => dto, dto.ExpectedUpdatedAt, ChangeSource.FromAdmin(user), BuildWriteRule.Any, null, ct),
                updated => TypedResults.Ok(updated));

        public static async Task<IResult> Delete(int id, BuildService builds, ClaimsPrincipal user, CancellationToken ct) =>
            ToHttp(await builds.DeleteAsync(id, ChangeSource.FromAdmin(user), ct), _ => TypedResults.NoContent());

        /// <summary>The HTTP result of a build write. A conflict is the <c>buildChanged</c> 409 the admin form knows.</summary>
        public static IResult ToHttp<T>(ServiceResult<T> result, Func<T, IResult> success) =>
            result.Conflict != null
                ? ShopProblems.Code(StatusCodes.Status409Conflict, "buildChanged", result.Conflict)
                : result.ToHttp(success);

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/builds").RequireAuthorization(Policies.Admin);
                group.MapPost("", Create).WithValidation<CreateBuildDto>();
                group.MapPut("{id:int}", Update).WithValidation<UpdateBuildDto>();
                group.MapDelete("{id:int}", Delete);
            }
        }
    }
}
