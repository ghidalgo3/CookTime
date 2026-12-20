using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace CookTime.Test.API;

public partial class McpTests
{
    private const string FindFood = "search_nutrition_facts";
    private const string ReadLink = "get_ingredient_nutrition";
    private const string SetLink = "set_ingredient_nutrition";
    private const string Unlink = "unlink_ingredient_nutrition";

    [TestMethod]
    public async Task NutritionToolsRequireCurrentAdminAndScopedConsent()
    {
        using var web = Website(adminCookie: true);
        using var guest = Client();
        using var editor = await Connect(TestUserId, "cooktime.write cooktime.ingredients");
        var id = Guid.NewGuid();
        var food = Guid.NewGuid();
        var path = $"/api/ingredient/{id}/nutrition";
        var removePath = $"{path}?expectedNutritionFactsId={food}";
        var link = new { ingredient_id = id, nutrition_facts_id = food };
        var remove = new { ingredient_id = id, expected_nutrition_facts_id = food };
        var body = new { nutritionFactsId = food };
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await guest.PutAsJsonAsync(path, body)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await guest.DeleteAsync(removePath)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await web.GetAsync("/api/nutrition/search?query=egg")).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await web.PutAsJsonAsync(path, body)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await web.DeleteAsync(removePath)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await web.PostAsJsonAsync("/api/ingredient/internalupdate",
            new { ingredientId = id, expectedNutritionFactsId = food, ingredientNames = "Denied" })).StatusCode);
        await Call(editor, FindFood, new { query = "egg" }, 403);
        await Call(editor, SetLink, link, 403);
        await Call(editor, Unlink, remove, 403);

        await SetAdmin(true);
        using var recipes = await Connect(TestUserId, "cooktime.write");
        using var reader = await Connect(TestUserId, "cooktime.read cooktime.ingredients");
        await Call(recipes, ReadLink, new { ingredient_id = id }, 403);
        foreach (var restricted in new[] { recipes, reader })
        {
            await Call(restricted, SetLink, link, 403);
            await Call(restricted, Unlink, remove, 403);
        }
        var tools = (await Rpc(editor, "tools/list", new { }))["tools"]!.AsArray();
        foreach (var name in new[] { FindFood, ReadLink, SetLink, Unlink })
        {
            var tool = tools.Single(t => t!["name"]!.ToString() == name)!;
            bool write = name is SetLink or Unlink;
            Assert.AreEqual(!write, tool["annotations"]!["readOnlyHint"]?.GetValue<bool>() ?? false);
            Assert.AreEqual(write, tool["annotations"]!["destructiveHint"]?.GetValue<bool>() ?? true);
            var fields = tool["inputSchema"]!["properties"]!.AsObject();
            Assert.IsTrue(fields.ContainsKey(name == FindFood ? "query" : "ingredient_id"));
            if (write) Assert.IsTrue(fields.ContainsKey("expected_nutrition_facts_id"));
            Assert.IsFalse(fields.ContainsKey("userId"));
        }
        await Call(reader, FindFood, new { query = "" });
        await Call(reader, ReadLink, new { ingredient_id = id }, 404);
        await Call(editor, SetLink, new { ingredient_id = id, nutrition_facts_id = food, userId = TestUserId }, 400);
        await Call(editor, Unlink, new { ingredient_id = id, expected_nutrition_facts_id = food, isAdmin = true }, 400);
        await Call(editor, SetLink, link, 404);
        await SetAdmin(false);
        await Call(editor, SetLink, link, 403);
        await Call(editor, Unlink, remove, 403);
        Assert.AreEqual(HttpStatusCode.Forbidden, (await web.GetAsync(path)).StatusCode);
        Assert.HasCount(4, (await Rpc(editor, "tools/list", new { }))["tools"]!.AsArray());
    }

    [TestMethod]
    public async Task NutritionLinksDriveRecipeCalculationsAndProtectExistingMatches()
    {
        await SetAdmin(true);
        using var web = Website();
        using var client = await Connect(TestUserId, "cooktime.write cooktime.ingredients");
        var tag = TestUserId.ToString("N");
        var name = "Bread; Pão " + tag;
        var id = await CreateTestIngredientAsync(name);
        var legacy = Guid.NewGuid();
        var branded = Guid.NewGuid();
        const string barcode = "001234567890";
        var path = $"/api/ingredient/{id}/nutrition";
        var read = new { ingredient_id = id };
        var missing = new { query = tag, unlinked_only = true };
        try
        {
            await using var seed = DataSource.CreateCommand("""
                INSERT INTO cooktime.nutrition_facts(id, names, dataset, source_ids, nutrition_data, count_regex)
                VALUES ($1, ARRAY['White bread '||$3, 'Pão '||$3], 'usda_sr_legacy',
                    jsonb_build_object('ndbNumber','18073','fdcId',$3),
                    '{"description":"White bread","foodNutrients":[{"nutrient":{"name":"Energy","unitName":"kcal"},"amount":285}]}', 'slice'),
                    ($2, ARRAY['Bread '||$3], 'usda_branded', jsonb_build_object('gtinUpc',$4,'fdcId',$3),
                    '{"gtinUpc":"001234567890","brandOwner":"Test Bakery","description":"Loaf","ingredients":"flour","servingSizeUnit":"g",
                      "brandedFoodCategory":"Bread","foodNutrients":[{"nutrient":{"name":"Energy","unitName":"kcal"},"amount":250}]}', NULL)
                """);
            seed.Parameters.AddWithValue(legacy);
            seed.Parameters.AddWithValue(branded);
            seed.Parameters.AddWithValue(tag);
            seed.Parameters.AddWithValue(barcode);
            await seed.ExecuteNonQueryAsync();
            var recipe = await Db.CreateRecipeAsync(new()
            {
                OwnerId = TestUserId, Name = "Toast",
                Components = [new() { Ingredients = [new() {
                    Ingredient = new() { Id = id, Name = name }, Quantity = 100, Unit = "gram"
                }] }]
            });
            async Task<double> Calories() =>
                (await web.GetFromJsonAsync<JsonNode>($"/api/multipartrecipe/{recipe}/nutritionData"))!["recipe"]!["calories"]!.GetValue<double>();
            Assert.AreEqual(0d, await Calories());
            var before = await Call(client, ReadLink, read);
            Assert.IsNull(before["nutritionFacts"]);
            Assert.AreEqual(1, before["usage"]!.GetValue<int>());
            var queue = await Call(client, "search_ingredients", missing);
            Assert.AreEqual(id, queue["results"]![0]!["id"]!.GetValue<Guid>());
            Assert.IsTrue(JsonNode.DeepEquals(queue, await web.GetFromJsonAsync<JsonNode>(
                $"/api/ingredient/relationships?unlinkedOnly=true&query={tag}")));
            await Call(client, "search_ingredients", new { unlinked_only = true });
            await Call(client, "search_ingredients", new { query = tag, offset = -1 }, 400);
            var matches = await Call(client, FindFood, new { query = "Pão " + tag, dataset = "usda_sr_legacy" });
            Assert.IsTrue(JsonNode.DeepEquals(matches["results"], await web.GetFromJsonAsync<JsonNode>(
                $"/api/nutrition/search?query=P%C3%A3o%20{tag}&dataset=usda_sr_legacy")));
            Assert.AreEqual(legacy, matches["results"]![0]!["id"]!.GetValue<Guid>());
            var brand = await Call(client, FindFood, new { query = barcode, dataset = "usda_branded" });
            var product = brand["results"]!.AsArray().Single(r => r!["id"]!.GetValue<Guid>() == branded)!;
            Assert.AreEqual("Test Bakery", product["brand"]!.ToString());
            Assert.AreEqual(barcode, product["gtinUpc"]!.ToString());
            Assert.HasCount(2, (await Call(client, FindFood, new { query = tag }))["results"]!.AsArray());
            Assert.IsEmpty((await Call(client, FindFood, new { query = "%" + tag }))["results"]!.AsArray());
            Assert.IsTrue((await Call(client, FindFood, new { query = "18073" }))["results"]!.AsArray().Any(r => r!["id"]!.GetValue<Guid>() == legacy));
            await Call(client, FindFood, new { query = tag, dataset = "unknown" }, 400);
            await Call(client, SetLink, new { ingredient_id = id, nutrition_facts_id = Guid.Empty }, 400);
            await Call(client, SetLink, new { ingredient_id = id, nutrition_facts_id = Guid.NewGuid() }, 404);
            var first = await Call(client, SetLink, new { ingredient_id = id, nutrition_facts_id = legacy });
            Assert.IsTrue(JsonNode.DeepEquals(first, await web.GetFromJsonAsync<JsonNode>(path)));
            Assert.AreEqual(285d, await Calories());
            using var admin = Website(adminCookie: true);
            var oldRow = (await admin.GetFromJsonAsync<JsonArray>("/api/ingredient/unified"))!
                .Single(row => row!["ingredientId"]!.GetValue<Guid>() == id)!;
            Assert.AreEqual(legacy, oldRow["expectedNutritionFactsId"]!.GetValue<Guid>());
            oldRow["ingredientNames"] = "Stale edit";
            Assert.IsEmpty((await Call(client, "search_ingredients", missing))["results"]!.AsArray());
            await Call(client, SetLink, new { ingredient_id = id, nutrition_facts_id = branded }, 409);
            Assert.AreEqual(HttpStatusCode.Conflict, (await web.PutAsJsonAsync(path, new { nutritionFactsId = branded })).StatusCode);
            var changed = await web.PutAsJsonAsync(path, new { nutritionFactsId = branded, expectedNutritionFactsId = legacy });
            changed.EnsureSuccessStatusCode();
            const string editorPath = "/api/ingredient/internalupdate";
            Assert.AreEqual(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync(editorPath, oldRow)).StatusCode);
            Assert.AreEqual(name, (await Call(client, ReadLink, read))["name"]!.ToString());
            await Call(client, Unlink, new { ingredient_id = id, expected_nutrition_facts_id = legacy }, 409);
            Assert.AreEqual(HttpStatusCode.Conflict, (await web.DeleteAsync($"{path}?expectedNutritionFactsId={legacy}")).StatusCode);
            var current = await Call(client, ReadLink, read);
            Assert.IsTrue(JsonNode.DeepEquals(current, await changed.Content.ReadFromJsonAsync<JsonNode>()));
            Assert.IsTrue(JsonNode.DeepEquals(product, current["nutritionFacts"]));
            Assert.AreEqual(250d, await Calories());
            var cleared = await Call(client, Unlink, new { ingredient_id = id, expected_nutrition_facts_id = branded });
            Assert.IsTrue(JsonNode.DeepEquals(before, cleared));
            Assert.IsTrue(JsonNode.DeepEquals(before, await web.GetFromJsonAsync<JsonNode>(path)));
            Assert.AreEqual(0d, await Calories());
            var form = new { ingredientId = id, ingredientNames = name, expectedNutritionFactsId = (Guid?)null, gtinUpc = barcode };
            var saved = await admin.PostAsJsonAsync(editorPath, form);
            saved.EnsureSuccessStatusCode();
            var newRow = await saved.Content.ReadFromJsonAsync<JsonNode>();
            Assert.AreEqual(branded, newRow!["expectedNutritionFactsId"]!.GetValue<Guid>());
            (await admin.PostAsJsonAsync(editorPath, newRow)).EnsureSuccessStatusCode();
            await Call(client, Unlink, new { ingredient_id = id, expected_nutrition_facts_id = branded });
            await using var history = DataSource.CreateCommand("""
                SELECT previous_facts_id, nutrition_facts_id, changed_by
                FROM cooktime.ingredient_nutrition_history WHERE ingredient_id = $1 ORDER BY id
                """);
            history.Parameters.AddWithValue(id);
            await using (var rows = await history.ExecuteReaderAsync())
            {
                Guid? prior = null;
                foreach (var target in new Guid?[] { legacy, branded, null, branded, null })
                {
                    Assert.IsTrue(await rows.ReadAsync());
                    Assert.AreEqual(prior, rows.GetValue(0) as Guid?);
                    Assert.AreEqual(target, rows.GetValue(1) as Guid?);
                    Assert.AreEqual(TestUserId, rows.GetGuid(2));
                    prior = target;
                }
                Assert.IsFalse(await rows.ReadAsync());
            }
            // Two editors trying to claim an unlinked ingredient cannot silently replace one another.
            var responses = await Task.WhenAll(new[] { legacy, branded }.Select(food =>
                web.PutAsJsonAsync(path, new { nutritionFactsId = food })));
            CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict },
                responses.Select(response => response.StatusCode).ToArray());
            var winner = (await Call(client, ReadLink, read))["nutritionFacts"]!["id"]!.GetValue<Guid>();
            var replacement = winner == legacy ? branded : legacy;
            await Call(client, SetLink, new { ingredient_id = id, nutrition_facts_id = replacement, expected_nutrition_facts_id = winner });
            var deleted = await web.DeleteAsync($"{path}?expectedNutritionFactsId={replacement}");
            deleted.EnsureSuccessStatusCode();
            Assert.IsTrue(JsonNode.DeepEquals(before, await deleted.Content.ReadFromJsonAsync<JsonNode>()));
            Assert.AreEqual(100d, (await Db.GetRecipeByIdAsync(recipe))!.RecipeComponents![0].Ingredients![0].Quantity);
        }
        finally
        {
            await using var audit = DataSource.CreateCommand("DELETE FROM cooktime.ingredient_nutrition_history WHERE ingredient_id=$1");
            audit.Parameters.AddWithValue(id);
            await audit.ExecuteNonQueryAsync();
            await DeleteTestIngredientAsync(id);
            await using var cleanup = DataSource.CreateCommand("DELETE FROM cooktime.nutrition_facts WHERE id IN ($1,$2)");
            cleanup.Parameters.AddWithValue(legacy);
            cleanup.Parameters.AddWithValue(branded);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
