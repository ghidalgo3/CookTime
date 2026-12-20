using Npgsql;

namespace CookTime.Services;

public sealed record IngredientResult(int Status, object Body)
{
    public static IngredientResult Error(int status, string message) => new(status, new { status, message });
    public IResult Http() => Results.Json(Body, statusCode: Status);
}

public sealed partial class IngredientCuration(NpgsqlDataSource db, RecipeService actors, CookTimeDB catalog)
{
    public async Task<bool> IsAdminAsync(Guid userId) =>
        await actors.GetActorAsync(userId) is { IsAdministrator: true };

    private async Task<IngredientResult> Authorized(Guid userId, Func<Task<IngredientResult>> operation)
    {
        if (userId == Guid.Empty || await actors.GetActorAsync(userId) is not { } actor)
            return IngredientResult.Error(401, "Sign in to CookTime.");
        if (!actor.IsAdministrator)
            return IngredientResult.Error(403, "Administrator role required.");
        return await operation();
    }

    public Task<IngredientResult> SearchAsync(Guid userId, string? query, bool unlinkedOnly = false, int offset = 0) => Authorized(userId, async () =>
    {
        query = query?.Trim() ?? "";
        if ((!unlinkedOnly && query.Length == 0) || query.Contains('\0') || offset < 0)
            return Invalid("Supply a nonblank search unless listing unlinked ingredients, and a nonnegative offset.");
        await using var cmd = db.CreateCommand("""
            SELECT i.id, i.name, COALESCE(r.purchase_id, y.purchase_id),
                counts.usage, i.nutrition_facts_id
            FROM cooktime.ingredients i
            CROSS JOIN LATERAL (SELECT count(*) AS usage FROM cooktime.ingredient_requirements ir
                WHERE ir.ingredient_id = i.id) counts
            LEFT JOIN cooktime.ingredient_relationships r ON r.purchase_id = i.id
            LEFT JOIN cooktime.ingredient_yields y ON y.ingredient_id = i.id
            WHERE strpos(lower(i.name),lower($1)) > 0
              AND (NOT $2 OR i.nutrition_facts_id IS NULL)
            ORDER BY lower(i.name) = lower($1) DESC, CASE WHEN $2 THEN counts.usage END DESC, lower(i.name), i.id LIMIT 30 OFFSET $3
            """);
        cmd.Parameters.AddWithValue(query);
        cmd.Parameters.AddWithValue(unlinkedOnly);
        cmd.Parameters.AddWithValue(offset);
        await using var reader = await cmd.ExecuteReaderAsync();
        var results = new List<object>();
        while (await reader.ReadAsync())
            results.Add(new { id = reader.GetGuid(0), name = reader.GetString(1),
                purchaseId = reader.IsDBNull(2) ? (Guid?)null : reader.GetGuid(2), usage = reader.GetInt64(3),
                nutritionFactsId = reader.IsDBNull(4) ? (Guid?)null : reader.GetGuid(4) });
        return new(200, new { results });
    });
}
