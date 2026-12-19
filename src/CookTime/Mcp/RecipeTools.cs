using System.ComponentModel;
using CookTime.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Npgsql;
using OpenIddict.Abstractions;

namespace CookTime.Mcp;

[McpServerToolType]
public sealed class RecipeTools(RecipeService recipes, IHttpContextAccessor contexts, ILogger<RecipeTools> logger)
{
    [McpServerTool(Name = "search_recipe", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Search with plain website search text. Returns the first 30 summaries. Blank text lists recipes. Use a result's id with get_recipe.")]
    public Task<CallToolResult> Search(string query) => Execute(false, async _ =>
    {
        if (query is null) return Error(400, "Supply a query string.");
        var page = await recipes.SearchAsync(query);
        return Result(new { results = page.Results });
    });

    [McpServerTool(Name = "get_recipe", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read a recipe by UUID. Return recipe_body unchanged except for intended edits when updating.")]
    public Task<CallToolResult> Get(Guid recipe_id) => Execute(false, async _ =>
    {
        if (recipe_id == Guid.Empty) return InvalidId();
        var detail = await recipes.GetAsync(recipe_id);
        return detail is null ? Failure(RecipeWriteStatus.Missing) :
            Result(new { recipe_id, recipe_body = RecipeBody.From(detail) });
    });

    [McpServerTool(Name = "create_or_update_recipe", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Omit recipe_id or pass null to create once. With an ID, replace the entire editable recipe from get_recipe, including nulls and arrays. Use an existing ingredient id or set isNew=true with a name and no id.")]
    public Task<CallToolResult> Save(RequestContext<CallToolRequestParams> request, RecipeBody recipe_body,
        Guid? recipe_id = null) => Execute(true, async actor =>
    {
        if (recipe_id == Guid.Empty) return InvalidId();
        var args = request.Params!.Arguments!;
        if (recipe_body is null || args.Keys.Any(k => k is not ("recipe_id" or "recipe_body")))
            return Error(400, "Expected recipe_body and optional recipe_id.");
        if (recipe_id.HasValue && !recipe_body.IsComplete(args["recipe_body"]))
            return Error(400, "Replacement requires the complete recipe_body from get_recipe.");

        var (status, id) = await recipes.SaveAsync(actor, recipe_id, recipe_body.ToDto());
        return status == RecipeWriteStatus.Success
            ? Result(new { recipe_id = id, created = !recipe_id.HasValue }) : Failure(status);
    });

    [McpServerTool(Name = "delete_recipe", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Permanently delete the identified recipe and attempt to remove its images. Resolve any ambiguity first.")]
    public Task<CallToolResult> Delete(Guid recipe_id) => Execute(true, async actor =>
    {
        if (recipe_id == Guid.Empty) return InvalidId();
        var status = await recipes.DeleteAsync(actor, recipe_id);
        return status == RecipeWriteStatus.Success ? Result(new { recipe_id, deleted = true }) : Failure(status);
    });

    private async Task<CallToolResult> Execute(bool write, Func<RecipeActor, Task<CallToolResult>> action)
    {
        var user = contexts.HttpContext!.User;
        if (write && !user.HasScope(McpServiceExtensions.WriteScope))
            return Error(403, "This tool requires cooktime.write.");
        try
        {
            if (!Guid.TryParse(user.GetClaim(OpenIddictConstants.Claims.Subject), out var id) ||
                await recipes.GetActorAsync(id) is not { } actor)
                return Error(401, "Reconnect your CookTime account.");
            return await action(actor);
        }
        catch (ValidationException ex) { return Error(400, ex.Message); }
        catch (PostgresException ex) when (ex.SqlState is "P0001" or "23503" or "22P02" or "23505")
        {
            return Error(400, "Check ingredient references, category IDs and units.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "MCP recipe operation failed");
            return Error(500, "The recipe operation could not be completed.");
        }
    }

    private static CallToolResult InvalidId() => Error(400, "Supply a nonempty recipe UUID.");

    private static CallToolResult Failure(RecipeWriteStatus status) => status switch
    {
        RecipeWriteStatus.Forbidden => Error(403, "Only the owner or an administrator can change this recipe."),
        RecipeWriteStatus.Missing => Error(404, "Recipe not found."),
        _ => Error(400, "Supply a valid recipe with a nonblank name.")
    };

    private static CallToolResult Error(int status, string message) => Result(new { status, message }, true);

    private static CallToolResult Result(object value, bool error = false)
    {
        var json = JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
        return new CallToolResult
        {
            IsError = error, StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }]
        };
    }
}
