using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using altinnendata_api.Constants;
using altinnendata_api.Features.ContentVersions;
using altinnendata_api.Infrastructure;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Faq
{
    /// <summary>Admin create, update, delete and reorder for FAQ items. Writes to an item go through <see cref="FaqService"/>.</summary>
    public static class FaqCommands
    {
        public static async Task<IResult> Create(FaqInput input, FaqService faq, ClaimsPrincipal user, CancellationToken ct) =>
            (await faq.CreateAsync(input, ChangeSource.FromAdmin(user), ct))
                .ToHttp(created => TypedResults.Created("/api/faq/admin", created));

        public static async Task<IResult> Update(int id, FaqInput input, FaqService faq, ClaimsPrincipal user, CancellationToken ct) =>
            (await faq.UpdateAsync(id, input, ChangeSource.FromAdmin(user), requireUnpublished: false, ct))
                .ToHttp(updated => TypedResults.Ok(updated));

        public static async Task<IResult> Delete(int id, FaqService faq, ClaimsPrincipal user, CancellationToken ct) =>
            (await faq.DeleteAsync(id, ChangeSource.FromAdmin(user), ct))
                .ToHttp(_ => TypedResults.NoContent());

        /// <summary>
        /// Sets the order of every item by its position in <see cref="FaqOrderInput.Ids"/>, which must name each
        /// item exactly once. Returns the admin list in the new order.
        /// </summary>
        public static async Task<IResult> Reorder(FaqOrderInput input, ApplicationDbContext db, CancellationToken ct)
        {
            var items = await db.FaqItems.ToListAsync(ct);
            var ids = input.Ids ?? [];

            var known = items.Select(f => f.Id).ToHashSet();
            if (ids.Count != known.Count || ids.Distinct().Count() != ids.Count || !ids.All(known.Contains))
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    [nameof(FaqOrderInput.Ids)] = ["The list must contain every FAQ item id exactly once."]
                });

            var byId = items.ToDictionary(f => f.Id);
            for (var i = 0; i < ids.Count; i++)
                byId[ids[i]].SortOrder = i;

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException ex) when (!DatabaseAbort.Is(ex))
            {
                return ItemChanged();
            }

            return TypedResults.Ok(await FaqQueries.AdminListAsync(db, ct));
        }

        private static IResult ItemChanged() =>
            TypedResults.Problem("The FAQ changed while saving. Reload and try again.", statusCode: StatusCodes.Status409Conflict);

        public class Endpoints : IEndpoint
        {
            public void Map(IEndpointRouteBuilder app)
            {
                var group = app.MapGroup("/api/faq").RequireAuthorization(Policies.Admin);
                group.MapPost("", Create).WithValidation<FaqInput>();
                group.MapPut("order", Reorder);
                group.MapPut("{id:int}", Update).WithValidation<FaqInput>();
                group.MapDelete("{id:int}", Delete);
            }
        }
    }
}
