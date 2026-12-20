using CookTime.Models.Contracts;
using CookTime.Services;
using Npgsql;

namespace CookTime.Routes;

public static class AdminRoutes
{
    private static bool ReferencesRelationship(PostgresException ex) =>
        ex.SqlState is PostgresErrorCodes.RestrictViolation or PostgresErrorCodes.ForeignKeyViolation &&
        ex.TableName is "ingredient_relationships" or "ingredient_yields";

    public static RouteGroupBuilder MapAdminRoutes(this RouteGroupBuilder group)
    {
        group.MapGet("/ingredient/internalUpdate", async (CookTimeDB cooktime) =>
        {
            var ingredients = await cooktime.GetIngredientsForAdminAsync();
            return Results.Ok(ingredients);
        });

        group.MapGet("/ingredient/unified", async (CookTimeDB cooktime) =>
        {
            var ingredients = await cooktime.GetIngredientsUnifiedAsync();
            return Results.Ok(ingredients);
        });

        group.MapGet("/ingredient/normalized", async (CookTimeDB cooktime) =>
        {
            var ingredients = await cooktime.GetNormalizedIngredientsAsync();
            return Results.Ok(ingredients);
        });

        group.MapPost("/ingredient/replace", async (CookTimeDB cooktime, MergeIngredientsDto request) =>
        {
            // Validate that the two ingredients are different
            if (request.FromIngredientId == request.ToIngredientId)
            {
                return Results.BadRequest("Cannot merge an ingredient with itself");
            }

            try
            {
                await cooktime.MergeIngredientsAsync(request.FromIngredientId, request.ToIngredientId);
                return Results.Ok();
            }
            catch (PostgresException ex) when (ReferencesRelationship(ex))
            {
                return Results.Conflict("Remove the ingredient relationship first.");
            }
            catch (PostgresException ex) when (ex.SqlState == "P0001") // Custom exception from stored procedure
            {
                return Results.BadRequest(ex.MessageText);
            }
        });

        group.MapDelete("/ingredient/{ingredientId:guid}", async (CookTimeDB cooktime, Guid ingredientId) =>
        {
            try
            {
                await cooktime.DeleteIngredientAsync(ingredientId);
                return Results.NoContent();
            }
            catch (PostgresException ex) when (ReferencesRelationship(ex))
            {
                return Results.Conflict("Remove the ingredient relationship first.");
            }
            catch (PostgresException ex) when (ex.SqlState == "P0001")
            {
                return Results.BadRequest(ex.MessageText);
            }
        });

        return group;
    }
}