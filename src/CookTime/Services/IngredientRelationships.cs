using CookTime.Models;
using Npgsql;

namespace CookTime.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IngredientYield(Guid IngredientId, double Quantity, string Unit);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IngredientRelationshipBody(string Preparation, [property: JsonRequired] bool Estimated, IngredientYield[] Outputs,
    Guid? ExpectedRevision = null);

public sealed partial class IngredientCuration
{
    private static IngredientResult Invalid(string message) => IngredientResult.Error(400, message);
    private static IngredientResult Missing() => IngredientResult.Error(404, "Ingredient or relationship not found.");
    private static IngredientResult Conflict(string message) => IngredientResult.Error(409, message);

    public Task<IngredientResult> GetAsync(Guid userId, Guid ingredientId) => Authorized(userId, async () =>
    {
        if (ingredientId == Guid.Empty) return Invalid("Supply a nonempty ingredient UUID.");
        await using var cmd = db.CreateCommand("""
            SELECT r.purchase_id, r.preparation, r.estimated, r.revision, y.ingredient_id, y.quantity, y.unit::text, parent.name, child.name
            FROM cooktime.ingredient_relationships r JOIN cooktime.ingredient_yields y USING (purchase_id)
            JOIN cooktime.ingredients parent ON parent.id = r.purchase_id
            JOIN cooktime.ingredients child ON child.id = y.ingredient_id
            WHERE r.purchase_id = $1 OR r.purchase_id =
                (SELECT purchase_id FROM cooktime.ingredient_yields WHERE ingredient_id = $1)
            ORDER BY y.ingredient_id
            """);
        cmd.Parameters.AddWithValue(ingredientId);
        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return Missing();
        var outputs = new List<IngredientYield>();
        var names = new Dictionary<Guid,string> { [reader.GetGuid(0)] = reader.GetString(7) };
        var result = new { purchaseId = reader.GetGuid(0), names, preparation = reader.GetString(1),
            estimated = reader.GetBoolean(2), revision = reader.GetGuid(3), outputs };
        do
        {
            names[reader.GetGuid(4)] = reader.GetString(8);
            outputs.Add(new(reader.GetGuid(4), reader.GetDouble(5), reader.GetString(6)));
        } while (await reader.ReadAsync());
        return new(200, result);
    });

    public Task<IngredientResult> SaveAsync(Guid userId, Guid purchaseId, IngredientRelationshipBody? body) =>
        Authorized(userId, async () =>
        {
            if (body is null || string.IsNullOrWhiteSpace(body.Preparation) || body.Preparation.Trim().Length > 120 ||
                body.Preparation.Contains('\0') || body.Outputs is not { Length: > 0 })
                return Invalid("Supply a preparation (1–120 characters) and all outputs.");
            var ids = new HashSet<Guid> { purchaseId };
            foreach (var output in body.Outputs)
            {
                if (output is null || output.IngredientId == Guid.Empty || !ids.Add(output.IngredientId) ||
                    !double.IsFinite(output.Quantity) || output.Quantity <= 0 ||
                    !Enum.TryParse<Unit>(output.Unit, true, out var unit) || !Enum.IsDefined(unit) ||
                    unit.ToString().ToLowerInvariant() != output.Unit)
                    return Invalid("Each output needs a distinct ingredient other than the purchase, a positive finite quantity and a lowercase CookTime unit.");
            }
            return await ChangeAsync(userId, purchaseId, body.ExpectedRevision, body);
        });

    public Task<IngredientResult> DeleteAsync(Guid userId, Guid purchaseId, Guid expectedRevision) =>
        Authorized(userId, () => ChangeAsync(userId, purchaseId, expectedRevision, null));

    private async Task<IngredientResult> ChangeAsync(Guid userId, Guid purchaseId, Guid? expected, IngredientRelationshipBody? body)
    {
        if (purchaseId == Guid.Empty || expected == Guid.Empty) return Invalid("Supply nonempty UUIDs.");
        await using var conn = await db.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();
        NpgsqlCommand Command(string sql, params object[] args)
        {
            var cmd = new NpgsqlCommand(sql, conn, tx);
            foreach (var arg in args) cmd.Parameters.AddWithValue(arg);
            return cmd;
        }
        // Infrequent admin edits must serialize even when both competing parents are new.
        await using var gate = Command("LOCK TABLE cooktime.ingredient_relationships IN SHARE ROW EXCLUSIVE MODE");
        await gate.ExecuteNonQueryAsync();
        await using var current = Command("SELECT revision FROM cooktime.ingredient_relationships WHERE purchase_id = $1", purchaseId);
        var previous = (Guid?)await current.ExecuteScalarAsync();
        if (previous is null && expected.HasValue) return Missing();
        if (previous != expected) return Conflict("Relationship changed. Read it again before editing.");

        if (body is not null)
        {
            var children = body.Outputs.Select(o => o.IngredientId).ToArray();
            await using var overlap = Command("""
                SELECT EXISTS(SELECT FROM cooktime.ingredient_yields
                    WHERE ingredient_id = $1 OR (ingredient_id = ANY($2) AND purchase_id <> $1))
                    OR EXISTS(SELECT FROM cooktime.ingredient_relationships WHERE purchase_id = ANY($2))
                """, purchaseId, children);
            if (await overlap.ExecuteScalarAsync() is true)
                return Conflict("An output cannot also be a purchase or belong to another purchase.");
        }

        await using var remove = Command("DELETE FROM cooktime.ingredient_relationships WHERE purchase_id = $1", purchaseId);
        await remove.ExecuteNonQueryAsync();
        var revision = Guid.NewGuid();
        object result;
        if (body is null) result = new { purchaseId, deleted = true };
        else
        {
            var preparation = body.Preparation.Trim();
            try
            {
                await using var insert = Command("""
                    INSERT INTO cooktime.ingredient_relationships(purchase_id, preparation, estimated, revision)
                    VALUES ($1, $2, $3, $4)
                    """, purchaseId, preparation, body.Estimated, revision);
                await insert.ExecuteNonQueryAsync();
                await using var outputs = Command("""
                    INSERT INTO cooktime.ingredient_yields(purchase_id, ingredient_id, quantity, unit)
                    SELECT $1, id, quantity, unit::cooktime.unit FROM unnest($2::uuid[], $3::float8[], $4::text[]) AS o(id, quantity, unit)
                    """, purchaseId, body.Outputs.Select(o => o.IngredientId).ToArray(),
                    body.Outputs.Select(o => o.Quantity).ToArray(), body.Outputs.Select(o => o.Unit).ToArray());
                await outputs.ExecuteNonQueryAsync();
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
            {
                return Missing();
            }
            result = new { purchaseId, preparation, body.Estimated, revision, outputs = body.Outputs };
        }
        await using var history = Command("""
            INSERT INTO cooktime.ingredient_relationship_history(purchase_id, changed_by, revision, relationship)
            VALUES ($1, $2, $3, $4::jsonb)
            """, purchaseId, userId, revision, body is null ? DBNull.Value : JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
        await history.ExecuteNonQueryAsync();
        await tx.CommitAsync();
        return new(200, result);
    }
}
