using CookTime.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using OpenIddict.Abstractions;
using System.ComponentModel;
using System.Security.Claims;

namespace CookTime.Mcp;

[McpServerToolType]
public sealed class IngredientTools(IngredientCuration ingredients, IHttpContextAccessor contexts)
{
    public const string SearchName = "search_ingredients";
    public const string GetName = "get_ingredient_relationship";
    public const string SaveName = "set_ingredient_relationship";
    public const string DeleteName = "delete_ingredient_relationship";

    public const string NutritionSearchName = "search_nutrition_facts";
    public const string NutritionGetName = "get_ingredient_nutrition";
    public const string NutritionSetName = "set_ingredient_nutrition";
    public const string NutritionUnlinkName = "unlink_ingredient_nutrition";

    private static Guid Actor(ClaimsPrincipal user) =>
        Guid.TryParse(user.GetClaim(OpenIddictConstants.Claims.Subject), out var id) ? id : Guid.Empty;

    public static async ValueTask<ListToolsResult> FilterAsync(RequestContext<ListToolsRequestParams> request,
        ListToolsResult result)
    {
        var user = request.User;
        if (user?.HasScope(McpServiceExtensions.IngredientScope) != true ||
            !await request.Services!.GetRequiredService<IngredientCuration>().IsAdminAsync(Actor(user)))
            return new ListToolsResult { Tools = result.Tools.Where(t =>
                t.Name is not (SearchName or GetName or SaveName or DeleteName
                    or NutritionSearchName or NutritionGetName or NutritionSetName or NutritionUnlinkName)).ToList() };
        return result;
    }

    [McpServerTool(Name = SearchName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Find up to 30 CookTime ingredients by literal name or alias, with usage, purchaseId and nutritionFactsId. Set unlinked_only to list ingredients missing nutrition in usage order, optionally without a query. Offset starts at zero.")]
    public Task<CallToolResult> Search(string query = "", bool unlinked_only = false, int offset = 0) =>
        Run(false, user => ingredients.SearchAsync(user, query, unlinked_only, offset));

    [McpServerTool(Name = NutritionSearchName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Search up to 20 imported USDA foods by literal name or exact NDB, GTIN/UPC or FDC ID. Optional dataset is usda_sr_legacy or usda_branded. Preserve leading zeros. Compare preparation and brand before choosing a record UUID.")]
    public Task<CallToolResult> SearchNutrition(string query, string? dataset = null) =>
        Run(false, user => ingredients.SearchNutritionAsync(user, query, dataset));

    [McpServerTool(Name = NutritionGetName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read one shared CookTime ingredient, usage, unit mass and linked USDA record. nutritionFacts is null if unlinked. Read before editing.")]
    public Task<CallToolResult> GetNutrition(Guid ingredient_id) =>
        Run(false, user => ingredients.GetNutritionAsync(user, ingredient_id));

    [McpServerTool(Name = NutritionSetName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Link the shared ingredient to an existing USDA record UUID from search_nutrition_facts. Omit expected_nutrition_facts_id only for an unlinked ingredient. To replace, pass the current nutritionFacts.id. Affects nutrition across recipes. Resolve ambiguity with the administrator first.")]
    public Task<CallToolResult> SetNutrition(RequestContext<CallToolRequestParams> request, Guid ingredient_id,
        Guid nutrition_facts_id, Guid? expected_nutrition_facts_id = null) =>
        Run(true, user => request.Params!.Arguments!.Keys.Any(k => k is not ("ingredient_id" or "nutrition_facts_id" or "expected_nutrition_facts_id"))
            ? Task.FromResult(IngredientResult.Error(400, "Unexpected nutrition link argument."))
            : ingredients.SetNutritionAsync(user, ingredient_id, new(nutrition_facts_id, expected_nutrition_facts_id)));

    [McpServerTool(Name = NutritionUnlinkName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove only the shared ingredient's nutrition link using its current nutritionFacts.id. Keeps the USDA record, ingredient, recipes and relationships.")]
    public Task<CallToolResult> UnlinkNutrition(RequestContext<CallToolRequestParams> request, Guid ingredient_id,
        Guid expected_nutrition_facts_id) =>
        Run(true, user => request.Params!.Arguments!.Keys.Any(k => k is not ("ingredient_id" or "expected_nutrition_facts_id"))
            ? Task.FromResult(IngredientResult.Error(400, "Unexpected nutrition unlink argument."))
            : ingredients.UnlinkNutritionAsync(user, ingredient_id, expected_nutrition_facts_id));

    [McpServerTool(Name = GetName, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read the complete preparation, revision and simultaneous outputs for a purchase or output ingredient UUID.")]
    public Task<CallToolResult> Get(Guid ingredient_id) => Run(false, user => ingredients.GetAsync(user, ingredient_id));

    [McpServerTool(Name = SaveName, ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Save all outputs from ONE purchased item. Set preparation, estimated, and outputs with ingredientId, quantity and lowercase CookTime unit. Omit expectedRevision for creation only. To replace, supply the current revision and all outputs.")]
    public Task<CallToolResult> Save(RequestContext<CallToolRequestParams> request, Guid purchase_id, IngredientRelationshipBody relationship) =>
        Run(true, user => request.Params!.Arguments!.Keys.Any(k => k is not ("purchase_id" or "relationship"))
            ? Task.FromResult(IngredientResult.Error(400, "Expected purchase_id and relationship."))
            : ingredients.SaveAsync(user, purchase_id, relationship));

    [McpServerTool(Name = DeleteName, ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Remove a purchase's entire preparation using its current revision. Leaves ingredients and recipes untouched.")]
    public Task<CallToolResult> Delete(RequestContext<CallToolRequestParams> request, Guid purchase_id, Guid expected_revision) =>
        Run(true, user => request.Params!.Arguments!.Keys.Any(k => k is not ("purchase_id" or "expected_revision"))
            ? Task.FromResult(IngredientResult.Error(400, "Expected purchase_id and expected_revision."))
            : ingredients.DeleteAsync(user, purchase_id, expected_revision));

    private async Task<CallToolResult> Run(bool write, Func<Guid, Task<IngredientResult>> operation)
    {
        var user = contexts.HttpContext!.User;
        var result = !user.HasScope(McpServiceExtensions.IngredientScope) || (write && !user.HasScope(McpServiceExtensions.WriteScope))
            ? IngredientResult.Error(403, "Ingredient consent is required. Changes also require cooktime.write.")
            : await operation(Actor(user));
        // The website autocomplete consumes a bare array. MCP structured content must be an object.
        object body = result.Body is IEnumerable<Models.Contracts.NutritionFactsSearchDto> results
            ? new { results } : result.Body;
        var json = JsonSerializer.SerializeToElement(body, JsonSerializerOptions.Web);
        return new CallToolResult
        {
            IsError = result.Status >= 400, StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }]
        };
    }
}
