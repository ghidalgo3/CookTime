using CookTime.Models.Contracts;
using Npgsql;
using NpgsqlTypes;

namespace CookTime.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NutritionLinkBody(Guid NutritionFactsId, Guid? ExpectedNutritionFactsId = null);

public sealed partial class IngredientCuration
{
    public Task<IngredientResult> SearchNutritionAsync(Guid userId, string? query, string? dataset) =>
        Authorized(userId, async () =>
        {
            dataset = string.IsNullOrWhiteSpace(dataset) ? null : dataset.Trim();
            if (dataset is not (null or "usda_sr_legacy" or "usda_branded") || query?.Contains('\0') == true)
                return Invalid("Use a valid query and either usda_sr_legacy or usda_branded.");
            if (string.IsNullOrWhiteSpace(query)) return new(200, Array.Empty<NutritionFactsSearchDto>());
            return new(200, await catalog.SearchNutritionFactsAsync(query.Trim(), dataset));
        });

    public Task<IngredientResult> GetNutritionAsync(Guid userId, Guid ingredientId) =>
        Authorized(userId, async () =>
        {
            if (ingredientId == Guid.Empty) return Invalid("Supply a nonempty ingredient UUID.");
            await using var conn = await db.OpenConnectionAsync();
            return await ReadNutritionAsync(conn, ingredientId);
        });

    private static async Task<IngredientResult> ReadNutritionAsync(NpgsqlConnection conn, Guid ingredientId)
    {
        await using var cmd = new NpgsqlCommand($"""
            SELECT {CookTimeDB.NutritionColumns}, i.name, i.expected_unit_mass_kg,
                (SELECT count(*) FROM cooktime.ingredient_requirements WHERE ingredient_id = i.id)
            FROM cooktime.ingredients i
            LEFT JOIN cooktime.nutrition_facts nf ON nf.id = i.nutrition_facts_id
            WHERE i.id = $1
            """, conn);
        cmd.Parameters.AddWithValue(ingredientId);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return IngredientResult.Error(404, "Ingredient not found.");
        return new(200, new
        {
            ingredientId, name = reader.GetString(8),
            expectedUnitMassKg = reader.IsDBNull(9) ? (double?)null : reader.GetDouble(9),
            usage = reader.GetInt64(10),
            nutritionFacts = reader.IsDBNull(0) ? null : CookTimeDB.ReadNutritionRecord(reader)
        });
    }

    public Task<IngredientResult> SetNutritionAsync(Guid userId, Guid ingredientId, NutritionLinkBody link) =>
        Authorized(userId, () => ChangeNutritionAsync(userId, ingredientId, link.NutritionFactsId, link.ExpectedNutritionFactsId));

    public Task<IngredientResult> UnlinkNutritionAsync(Guid userId, Guid ingredientId, Guid expectedNutritionFactsId) =>
        Authorized(userId, () => ChangeNutritionAsync(userId, ingredientId, null, expectedNutritionFactsId));

    public Task<IngredientResult> UpdateAdminIngredientAsync(Guid userId, IngredientInternalUpdateDto form) =>
        Authorized(userId, () => ChangeNutritionAsync(userId, form.IngredientId, null, form.ExpectedNutritionFactsId, form));

    private async Task<IngredientResult> ChangeNutritionAsync(Guid userId, Guid ingredientId, Guid? target,
        Guid? expected, IngredientInternalUpdateDto? form = null)
    {
        if (ingredientId == Guid.Empty || target == Guid.Empty || expected == Guid.Empty)
            return Invalid("Supply nonempty ingredient and nutrition UUIDs.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        await using var current = new NpgsqlCommand(
            "SELECT nutrition_facts_id FROM cooktime.ingredients WHERE id = $1 FOR UPDATE", conn, tx);
        current.Parameters.AddWithValue(ingredientId);
        var previous = await current.ExecuteScalarAsync();
        if (previous is null) return IngredientResult.Error(404, "Ingredient not found.");
        if ((previous as Guid?) != expected)
            return Conflict("Nutrition link changed. Read the ingredient again before editing.");

        if (form is not null)
        {
            // The website accepts NDB numbers or barcodes. Preserve the precise UUID on unrelated edits.
            target = expected;
            bool legacy = form.NdbNumber > 0;
            if (legacy || !string.IsNullOrWhiteSpace(form.GtinUpc))
            {
                await using var resolve = new NpgsqlCommand("""
                    SELECT id FROM cooktime.nutrition_facts WHERE dataset = $1 AND source_ids->>$2 = $3
                    ORDER BY (id = $4) DESC, id LIMIT 2
                    """, conn, tx);
                resolve.Parameters.AddWithValue(legacy ? "usda_sr_legacy" : "usda_branded");
                resolve.Parameters.AddWithValue(legacy ? "ndbNumber" : "gtinUpc");
                resolve.Parameters.AddWithValue(legacy ? form.NdbNumber.ToString() : form.GtinUpc!.Trim());
                resolve.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)expected ?? DBNull.Value);
                await using var matches = await resolve.ExecuteReaderAsync();
                if (!await matches.ReadAsync()) return Invalid("No matching nutrition record.");
                target = matches.GetGuid(0);
                if (target != expected && await matches.ReadAsync())
                    return Invalid("Multiple foods have this code. Choose a specific nutrition record by UUID.");
            }
        }

        // Only the website editor can change names, expected mass and shared count rules.
        await using var update = new NpgsqlCommand("""
            UPDATE cooktime.ingredients SET nutrition_facts_id = $2 WHERE id = $1
              AND ($2 IS NULL OR EXISTS (SELECT FROM cooktime.nutrition_facts
                  WHERE id = $2 AND dataset IN ('usda_sr_legacy','usda_branded')))
            """, conn, tx);
        update.Parameters.AddWithValue(ingredientId);
        update.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)target ?? DBNull.Value);
        try
        {
            if (await update.ExecuteNonQueryAsync() == 0)
                return IngredientResult.Error(404, "Nutrition record not found.");
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return IngredientResult.Error(404, "Nutrition record not found.");
        }
        if (expected != target)
        {
            await using var audit = new NpgsqlCommand("""
                INSERT INTO cooktime.ingredient_nutrition_history
                    (ingredient_id, previous_facts_id, nutrition_facts_id, changed_by)
                VALUES ($1, $2, $3, $4)
                """, conn, tx);
            audit.Parameters.AddWithValue(ingredientId);
            audit.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)expected ?? DBNull.Value);
            audit.Parameters.AddWithValue(NpgsqlDbType.Uuid, (object?)target ?? DBNull.Value);
            audit.Parameters.AddWithValue(userId);
            await audit.ExecuteNonQueryAsync();
        }
        var result = form is null
            ? await ReadNutritionAsync(conn, ingredientId)
            : await SaveAdminFieldsAsync(conn, tx, form, target);
        if (result.Status == 200) await tx.CommitAsync();
        return result;
    }

    private static async Task<IngredientResult> SaveAdminFieldsAsync(NpgsqlConnection conn, NpgsqlTransaction tx,
        IngredientInternalUpdateDto form, Guid? target)
    {
        if (string.IsNullOrWhiteSpace(form.IngredientNames) ||
            !double.TryParse(form.ExpectedUnitMass, System.Globalization.CultureInfo.InvariantCulture, out var mass) ||
            !double.IsFinite(mass) || mass < 0)
            return Invalid("Enter an ingredient name and a nonnegative unit mass.");

        await using var edit = new NpgsqlCommand("""
            UPDATE cooktime.ingredients SET name = $2, expected_unit_mass_kg = $3 WHERE id = $1
            """, conn, tx);
        edit.Parameters.AddWithValue(form.IngredientId);
        edit.Parameters.AddWithValue(form.IngredientNames);
        edit.Parameters.AddWithValue(mass);
        await edit.ExecuteNonQueryAsync();

        form.ExpectedNutritionFactsId = target;
        form.NutritionDescription = "";
        form.NdbNumber = 0;
        form.GtinUpc = "";
        if (target is Guid id)
        {
            if (!string.IsNullOrEmpty(form.CountRegex))
            {
                await using var regex = new NpgsqlCommand(
                    "UPDATE cooktime.nutrition_facts SET count_regex = $2 WHERE id = $1", conn, tx);
                regex.Parameters.AddWithValue(id);
                regex.Parameters.AddWithValue(form.CountRegex);
                await regex.ExecuteNonQueryAsync();
            }
            await using var source = new NpgsqlCommand(
                $"SELECT {CookTimeDB.NutritionColumns}, nf.count_regex FROM cooktime.nutrition_facts nf WHERE nf.id = $1", conn, tx);
            source.Parameters.AddWithValue(id);
            await using var row = await source.ExecuteReaderAsync();
            await row.ReadAsync();
            var record = CookTimeDB.ReadNutritionRecord(row);
            form.NutritionDescription = record.Description ?? record.Name;
            form.NdbNumber = record.NdbNumber ?? 0;
            form.GtinUpc = record.GtinUpc ?? "";
            form.CountRegex = row.IsDBNull(8) ? "" : row.GetString(8);
        }
        return new(200, form);
    }
}
