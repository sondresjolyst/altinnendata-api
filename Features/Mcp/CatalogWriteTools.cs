using System.ComponentModel;
using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using SjolystInnovation.AppKit.Mcp;
using altinnendata_api.Features.Components;
using altinnendata_api.Models;

namespace altinnendata_api.Features.Mcp
{
    /// <summary>
    /// Write tools for the parts catalog. The assistant can add a manufacturer or a part that is missing, and never
    /// edit or remove one, which stays in admin. A match on an existing entry returns it instead of creating a copy.
    /// Both tools run the same validators and create logic as admin.
    /// </summary>
    public sealed class CatalogWriteTools(
        ApplicationDbContext db,
        IValidator<ManufacturerInput> manufacturerValidator,
        IValidator<PartInput> partValidator)
    {
        public const string UnknownCategory = "Unknown category. Use a category id from list_catalog.";

        public const string UnknownManufacturer = "Unknown manufacturer. Use a manufacturer id from list_catalog or add it with add_manufacturer.";

        public const string MatchRemoved = "A matching part was removed while this one was added. Try again.";

        [McpServerTool(Name = "add_manufacturer", Title = "Add a manufacturer", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
        [Description("Adds a manufacturer to the parts catalog, for example Intel or Corsair. A manufacturer with the same name, in any case, is not created again. Its id is returned with existing true. It only adds. It never edits or removes a manufacturer. Returns { id, name, existing }.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> AddManufacturer(
            [Description("The manufacturer name, at most 80 characters.")] string name,
            CancellationToken ct = default)
        {
            var input = new ManufacturerInput(name ?? "");
            var validation = await manufacturerValidator.ValidateAsync(input, ct);
            if (!validation.IsValid) return Invalid(validation);

            var (manufacturer, existing) = await Manufacturers.CreateCoreAsync(input.Name, db, ct);
            return ToolResults.Ok(new { manufacturer.Id, manufacturer.Name, Existing = existing });
        }

        [McpServerTool(Name = "add_catalog_part", Title = "Add a part to the catalog", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
        [Description("Adds a part to the parts catalog. Call list_catalog first and only add a part that is missing. A part with the same category, manufacturer and name, in any case, is not created again. Its id is returned with existing true. Use the id as componentPartId in a computer. It only adds. It never edits or removes a part. Returns { id, existing }.")]
        [Authorize(Policy = AppKitMcpPolicies.Write)]
        public async Task<CallToolResult> AddCatalogPart(
            [Description("The category id from list_catalog.")] int categoryId,
            [Description("The part name, at most 160 characters.")] string name,
            [Description("The manufacturer id from list_catalog, or from add_manufacturer. Leave it out for a part with no manufacturer.")] int? manufacturerId = null,
            [Description("Short details such as size or speed, at most 300 characters.")] string? details = null,
            [Description("The name and details in English, as a list of objects with locale en, name and details. The Norwegian text is the name and details above, so do not give locale no.")] List<PartTranslationDto>? translations = null,
            CancellationToken ct = default)
        {
            var input = new PartInput
            {
                CategoryId = categoryId,
                ManufacturerId = manufacturerId,
                Name = name ?? "",
                Details = details,
                Translations = translations
            };
            var validation = await partValidator.ValidateAsync(input, ct);
            if (!validation.IsValid) return Invalid(validation);

            var created = await Parts.CreateCoreAsync(input, db, ct);
            return created.Status switch
            {
                PartCreateStatus.UnknownCategory => ToolResults.Error(UnknownCategory),
                PartCreateStatus.UnknownManufacturer => ToolResults.Error(UnknownManufacturer),
                PartCreateStatus.Duplicate when created.Id == null => ToolResults.Error(MatchRemoved),
                PartCreateStatus.Duplicate => ToolResults.Ok(new { Id = created.Id!.Value, Existing = true }),
                _ => ToolResults.Ok(new { Id = created.Id!.Value, Existing = false })
            };
        }

        private static CallToolResult Invalid(FluentValidation.Results.ValidationResult validation) =>
            ToolErrors.Invalid(
                validation.Errors
                    .GroupBy(e => e.PropertyName)
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray()),
                []);
    }
}
