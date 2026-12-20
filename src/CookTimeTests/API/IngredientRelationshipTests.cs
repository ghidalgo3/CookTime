using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CookTime.Test.API;

public partial class McpTests
{
    private HttpClient Website(bool adminCookie = false)
    {
        var client = Client();
        var cookie = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");
        var identity = new ClaimsIdentity([new("db_user_id", TestUserId.ToString()), new(ClaimTypes.Name, "Tester")], "Cookies");
        if (adminCookie) identity.AddClaim(new(ClaimTypes.Role, "Administrator"));
        var ticket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(new(identity), "Cookies"));
        client.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={ticket}");
        return client;
    }

    private async Task SetAdmin(bool admin)
    {
        await using var cmd = DataSource.CreateCommand("UPDATE cooktime.users SET roles = $1 WHERE id = $2");
        cmd.Parameters.AddWithValue(new[] { admin ? "Administrator" : "User" });
        cmd.Parameters.AddWithValue(TestUserId);
        await cmd.ExecuteNonQueryAsync();
    }

    [TestMethod]
    public async Task OnlyOneCompetingPurchaseCanClaimAnOutput()
    {
        using var web = Website();
        await SetAdmin(true);
        var parents = new[] { await CreateTestIngredientAsync("Lemon"), await CreateTestIngredientAsync("Lime") };
        var juice = await CreateTestIngredientAsync("Juice");
        var ids = parents.Append(juice).ToArray();
        try
        {
            var rule = new { preparation = "Squeeze", estimated = true,
                outputs = new[] { new { ingredientId = juice, quantity = 2, unit = "tablespoon" } } };
            var responses = await Task.WhenAll(parents.Select(id => web.PutAsJsonAsync($"/api/ingredient/relationships/{id}", rule)));
            CollectionAssert.AreEquivalent(new[] { HttpStatusCode.OK, HttpStatusCode.Conflict }, responses.Select(r => r.StatusCode).ToArray());
            var saved = await responses.Single(r => r.IsSuccessStatusCode).Content.ReadFromJsonAsync<JsonNode>();
            var path = $"/api/ingredient/relationships/{saved!["purchaseId"]}?expectedRevision={saved["revision"]}";
            Assert.AreEqual(HttpStatusCode.OK, (await web.DeleteAsync(path)).StatusCode);
        }
        finally
        {
            await ClearRelationships(ids);
        }
    }

    private async Task ClearRelationships(Guid[] ids)
    {
        await using var cleanup = DataSource.CreateCommand("""
            WITH cleared AS (DELETE FROM cooktime.ingredient_relationships WHERE purchase_id = ANY($1))
            DELETE FROM cooktime.ingredient_relationship_history WHERE purchase_id = ANY($1)
            """);
        cleanup.Parameters.AddWithValue(ids);
        await cleanup.ExecuteNonQueryAsync();
        foreach (var id in ids) await DeleteTestIngredientAsync(id);
    }

    [TestMethod]
    public async Task IngredientCurationRequiresLiveAdminAndExplicitConsent()
    {
        const string root = "/api/ingredient/relationships";
        const string get = "get_ingredient_relationship";
        const string save = "set_ingredient_relationship";
        const string delete = "delete_ingredient_relationship";
        using var client = await Connect(TestUserId, "cooktime.write cooktime.ingredients");
        using var web = Website();
        using var guest = Client();
        var tag = TestUserId.ToString("N");
        var egg = await CreateTestIngredientAsync("Egg; Ovo " + tag);
        var yolk = await CreateTestIngredientAsync("Yolk " + tag);
        var white = await CreateTestIngredientAsync("White " + tag);
        var path = $"{root}/{egg}";
        object Part(Guid ingredientId, double quantity = 1, string unit = "count") => new { ingredientId, quantity, unit };
        var rule = new { preparation = "Separate", estimated = false, outputs = new[] { Part(yolk), Part(white) } };
        var args = new { purchase_id = egg, relationship = rule };
        try
        {
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await guest.PutAsJsonAsync(path, rule)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await web.PutAsJsonAsync(path, rule)).StatusCode);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await web.DeleteAsync($"{path}?expectedRevision={Guid.NewGuid()}")).StatusCode);
            await Call(client, save, args, 403);
            await Call(client, delete, new { purchase_id = egg, expected_revision = Guid.NewGuid() }, 403);
            await Call(client, get, new { ingredient_id = egg }, 403);
            Assert.HasCount(4, (await Rpc(client,"tools/list",new {}))["tools"]!.AsArray());

            await SetAdmin(true);
            using var recipeOnly = await Connect(TestUserId, "cooktime.write");
            await Call(recipeOnly, save, args, 403);
            Assert.HasCount(4, (await Rpc(recipeOnly, "tools/list", new {}))["tools"]!.AsArray());
            using var reader = await Connect(TestUserId, "cooktime.read cooktime.ingredients");
            await Call(reader, save, args, 403);
            var tools = (await Rpc(client, "tools/list", new {}))["tools"]!.AsArray();
            Assert.HasCount(12, tools);
            foreach (var name in new[] { "search_ingredients", get, save, delete })
            {
                var tool = tools.Single(t => t!["name"]!.ToString() == name)!;
                bool write = name == save || name == delete;
                Assert.AreEqual(!write, tool["annotations"]!["readOnlyHint"]?.GetValue<bool>() ?? false);
                Assert.AreEqual(write, tool["annotations"]!["destructiveHint"]?.GetValue<bool>() ?? true);
                var schema = tool["inputSchema"]!["properties"]!.AsObject();
                Assert.IsTrue(schema.ContainsKey(write ? "purchase_id" : name == get ? "ingredient_id" : "query"));
            }
            var found = await Call(reader, "search_ingredients", new { query = "ovo " + tag });
            Assert.IsTrue(JsonNode.DeepEquals(found, await web.GetFromJsonAsync<JsonNode>($"{root}?query=ovo%20{tag}")));
            Assert.AreEqual(egg, found["results"]![0]!["id"]!.GetValue<Guid>());
            await Call(client, save, new { purchase_id = egg, relationship = rule, isAdmin = true }, 400);
            await Call(client, get, new { ingredient_id = egg }, 404);
            var created = await Call(client, save, args);
            var revision = created["revision"]!.GetValue<Guid>();
            var read = await web.GetFromJsonAsync<JsonNode>(path);
            Assert.IsTrue(JsonNode.DeepEquals(read, await Call(reader, get, new { ingredient_id = white })));
            Assert.HasCount(2, read!["outputs"]!.AsArray());
            Assert.AreEqual("White " + tag, read["names"]![white.ToString()]!.ToString());
            using var admin = Website(adminCookie: true);
            Assert.AreEqual(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/ingredient/{yolk}")).StatusCode);
            Assert.AreEqual(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/ingredient/replace",
                new { fromIngredientId = egg, toIngredientId = white })).StatusCode);
            await Call(client, save, args, 409);
            foreach (var outputs in new[] { new[]{Part(egg)}, new[]{Part(yolk), Part(yolk)}, new[]{Part(yolk,0)},
                new[]{Part(yolk, 1, "invalid")}, Array.Empty<object>() })
            {
                var invalid = new { preparation = "Separate", estimated = false, outputs, expectedRevision = revision };
                Assert.AreEqual(HttpStatusCode.BadRequest, (await web.PutAsJsonAsync(path, invalid)).StatusCode);
                await Call(client, save, new { purchase_id = egg, relationship = invalid }, 400);
            }
            var missing = new { preparation = "Test", estimated = false, outputs = new[] { Part(white), Part(Guid.NewGuid()) }, expectedRevision = revision };
            await Call(client, save, new { purchase_id = egg, relationship = missing }, 404);
            await Call(client, save, new { purchase_id = yolk, relationship = new { preparation = "Cycle", estimated = false, outputs = new[] { Part(egg) } } }, 409);
            Assert.IsTrue(JsonNode.DeepEquals(read, await web.GetFromJsonAsync<JsonNode>(path)));

            var update = new { preparation = "Separate", estimated = true, outputs = new[] { Part(yolk, 18, "gram"), Part(white, 30, "milliliter") }, expectedRevision = revision };
            var response = await web.PutAsJsonAsync(path, update);
            response.EnsureSuccessStatusCode();
            var revised = await Call(client, get, new { ingredient_id = yolk });
            Assert.IsTrue(revised["estimated"]!.GetValue<bool>());
            var current = revised["revision"]!.GetValue<Guid>();
            Assert.AreNotEqual(revision, current);
            Assert.AreEqual(HttpStatusCode.Conflict, (await web.PutAsJsonAsync(path, update)).StatusCode);
            await Call(client, delete, new { purchase_id = egg, expected_revision = revision }, 409);
            var removal = new { purchase_id = egg, expected_revision = current };
            await Call(reader, delete, removal, 403);
            await Call(client, delete, new { purchase_id = egg, expected_revision = current, userId = TestUserId }, 400);
            await SetAdmin(false);
            Assert.AreEqual(HttpStatusCode.Forbidden, (await admin.DeleteAsync($"{path}?expectedRevision={current}")).StatusCode);
            await Call(client, delete, removal, 403);
            Assert.HasCount(4, (await Rpc(client, "tools/list", new {}))["tools"]!.AsArray());
            await SetAdmin(true);
            await Call(client, delete, removal);
            Assert.AreEqual(HttpStatusCode.NotFound, (await web.GetAsync(path)).StatusCode);
            await using var audit = DataSource.CreateCommand("SELECT count(*) FROM cooktime.ingredient_relationship_history WHERE changed_by=$1 AND purchase_id=$2");
            audit.Parameters.AddWithValue(TestUserId);
            audit.Parameters.AddWithValue(egg);
            Assert.AreEqual(3L, (long)(await audit.ExecuteScalarAsync())!);
        }
        finally
        {
            await ClearRelationships([egg, yolk, white]);
        }
    }
}
