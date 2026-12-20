using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CookTime.Test.API;

[TestClass, DoNotParallelize]
public partial class McpTests : TestBase
{
    private const string Origin = "https://localhost";
    private static readonly string[] Callbacks =
    [
        "https://chatgpt.com/connector_platform_oauth_redirect",
        "https://claude.ai/api/mcp/auth_callback",
        "https://agent.meta.ai/api/hatch/oauth/callback"
    ];
    private readonly string clientId = $"test-{Guid.NewGuid()}";
    private WebApplicationFactory<Program> app = null!;

    [TestInitialize]
    public async Task Start()
    {
        await InitializeAsync(nameof(McpTests));
        app = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Development")
                .UseSetting("Mcp:Enabled", "true")
                .UseSetting("Mcp:Issuer", Origin);
            for (var i = 0; i < Callbacks.Length; i++)
            {
                builder.UseSetting($"Mcp:Clients:{i}:ClientId", $"{clientId}-{i}")
                    .UseSetting($"Mcp:Clients:{i}:DisplayName", $"Test client {i}")
                    .UseSetting($"Mcp:Clients:{i}:RedirectUris:0", Callbacks[i]);
            }
        });
    }

    [TestCleanup]
    public async Task Stop()
    {
        await app.DisposeAsync();
        foreach (var table in new[] { "OpenIddictTokens", "OpenIddictAuthorizations", "OpenIddictApplications" })
        {
            var column = table == "OpenIddictApplications" ? "Id" : "ApplicationId";
            await using var cmd = DataSource.CreateCommand($"""
                DELETE FROM cooktime."{table}" WHERE "{column}" IN
                (SELECT "Id" FROM cooktime."OpenIddictApplications" WHERE "ClientId" = ANY($1))
                """);
            cmd.Parameters.AddWithValue(Callbacks.Select((_, i) => $"{clientId}-{i}").ToArray());
            await cmd.ExecuteNonQueryAsync();
        }
        await CleanupAsync();
    }

    private HttpClient Client() => app.CreateClient(new() { BaseAddress = new(Origin), AllowAutoRedirect = false });

    // Start after Google sign-in. Exercise real consent, antiforgery, PKCE and bearer validation.
    private async Task<HttpClient> Connect(Guid user, string scope, int index = 0)
    {
        var registeredId = $"{clientId}-{index}";
        var callback = Callbacks[index];
        using var browser = Client();
        var cookie = app.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");
        var identity = new ClaimsIdentity([new("db_user_id", user.ToString()), new(ClaimTypes.Name, "Tester")], "Cookies");
        var ticket = cookie.TicketDataFormat.Protect(new AuthenticationTicket(new(identity), "Cookies"));
        browser.DefaultRequestHeaders.Add("Cookie", $"{cookie.Cookie.Name}={ticket}");
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await browser.PostAsJsonAsync("/mcp", new { })).StatusCode);

        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var fields = new Dictionary<string, string>
        {
            ["client_id"] = registeredId, ["response_type"] = "code", ["redirect_uri"] = callback,
            ["resource"] = Origin + "/mcp", ["scope"] = scope, ["code_challenge_method"] = "S256",
            ["code_challenge"] = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
        };
        var url = "/oauth/authorize?" + await new FormUrlEncodedContent(fields).ReadAsStringAsync();
        var html = await browser.GetStringAsync(url);
        StringAssert.Contains(html, $"Test client {index}");
        var csrf = Regex.Match(html, "name='__RequestVerificationToken' value='([^']+)'");
        Assert.IsTrue(csrf.Success, html);
        fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(csrf.Groups[1].Value);
        fields["decision"] = "allow";
        var consent = await browser.PostAsync("/oauth/authorize", new FormUrlEncodedContent(fields));
        Assert.AreEqual(HttpStatusCode.Redirect, consent.StatusCode, await consent.Content.ReadAsStringAsync());
        Assert.AreEqual(callback, consent.Headers.Location!.GetLeftPart(UriPartial.Path));
        var code = QueryHelpers.ParseQuery(consent.Headers.Location!.Query)["code"].ToString();
        Assert.IsFalse(string.IsNullOrEmpty(code));
        var client = Client();
        var token = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = registeredId, ["code"] = code, ["code_verifier"] = verifier, ["redirect_uri"] = callback,
            ["grant_type"] = "authorization_code", ["resource"] = Origin + "/mcp"
        }));
        var json = await token.Content.ReadAsStringAsync();
        Assert.IsTrue(token.IsSuccessStatusCode, json);
        client.DefaultRequestHeaders.Authorization = new("Bearer", JsonNode.Parse(json)!["access_token"]!.ToString());
        client.DefaultRequestHeaders.Add("Accept", "application/json, text/event-stream");
        return client;
    }

    private static async Task<JsonNode> Rpc(HttpClient client, string method, object parameters)
    {
        var response = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method, @params = parameters });
        var text = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(response.IsSuccessStatusCode, $"{response.StatusCode}: {text}");
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
            text = text.Split('\n').Last(line => line.StartsWith("data:"))[5..];
        var message = JsonNode.Parse(text)!;
        Assert.IsNull(message["error"], text);
        return message["result"]!;
    }

    private static async Task<JsonNode> Call(HttpClient client, string name, object arguments, int? error = null)
    {
        var result = await Rpc(client, "tools/call", new { name, arguments });
        Assert.AreEqual(error.HasValue, result["isError"]?.GetValue<bool>() ?? false, result.ToString());
        var content = result["structuredContent"]!;
        if (error.HasValue) Assert.AreEqual(error.Value, content["status"]!.GetValue<int>());
        return content;
    }

    [TestMethod]
    public async Task DiscoveryAndReadOnlyScope()
    {
        using var client = await Connect(TestUserId, "cooktime.read");
        for (var i = 1; i < Callbacks.Length; i++)
        {
            using var other = await Connect(TestUserId, "openid offline_access cooktime.read", i);
            await Call(other, "search_recipe", new { query = "" });
        }
        var metadata = await client.GetFromJsonAsync<JsonObject>("/.well-known/oauth-protected-resource/mcp");
        Assert.AreEqual(Origin + "/mcp", metadata!["resource"]!.ToString());
        var init = await Rpc(client, "initialize", new
        {
            protocolVersion = "2025-11-25", capabilities = new { }, clientInfo = new { name = "test", version = "1" }
        });
        Assert.AreEqual("CookTime", init["serverInfo"]!["name"]!.ToString());
        var tools = (await Rpc(client, "tools/list", new { }))["tools"]!.AsArray();
        CollectionAssert.AreEquivalent(new[] { "search_recipe", "get_recipe", "create_or_update_recipe", "delete_recipe" },
            tools.Select(t => t!["name"]!.ToString()).ToArray());
        foreach (var tool in tools)
        {
            var readOnly = tool!["name"]!.ToString() is "get_recipe" or "search_recipe";
            Assert.AreEqual(readOnly, tool["annotations"]!["readOnlyHint"]?.GetValue<bool>() ?? false);
            Assert.AreEqual(!readOnly, tool["annotations"]!["destructiveHint"]?.GetValue<bool>() ?? true);
            var properties = tool["inputSchema"]!["properties"]!.AsObject();
            Assert.IsTrue(properties.ContainsKey(tool["name"]!.ToString() == "search_recipe" ? "query" : "recipe_id"));
        }
        await Call(client, "search_recipe", new { query = "" });
        await Call(client, "delete_recipe", new { recipe_id = Guid.NewGuid() }, 403);
        await Call(client, "create_or_update_recipe", new { recipe_body = new { name = "Denied" } }, 403);
    }

    [TestMethod]
    public async Task InvalidWritesAreAtomicAndSearchReturnsFirstPage()
    {
        using var client = await Connect(TestUserId, "cooktime.write");
        const string save = "create_or_update_recipe";
        var name = $"cooktest{TestUserId:N}";
        await Call(client, save, new { recipe_id = Guid.Empty, recipe_body = new { name } }, 400);
        await Call(client, save, new { recipe_body = new { name, categoryIds = new[] { Guid.NewGuid() } } }, 400);
        var malformed = await Rpc(client, "tools/call", new { name = save,
            arguments = new { recipe_id = "invalid", recipe_body = new { name } } });
        Assert.IsTrue(malformed["isError"]!.GetValue<bool>());
        var noMatch = await Call(client, "search_recipe", new { query = name });
        Assert.IsEmpty(noMatch["results"]!.AsArray());

        await using var seed = DataSource.CreateCommand("""
            INSERT INTO cooktime.recipes(name,owner_id) SELECT $1,$2 FROM generate_series(1,31)
            """);
        seed.Parameters.AddWithValue(name);
        seed.Parameters.AddWithValue(TestUserId);
        await seed.ExecuteNonQueryAsync();
        var page = await Call(client, "search_recipe", new { query = name });
        Assert.HasCount(30, page["results"]!.AsArray());
        var rest = await client.GetFromJsonAsync<JsonObject>("/api/multipartrecipe?search=" + name);
        Assert.IsTrue(JsonNode.DeepEquals(rest!["results"], page["results"]));

        client.DefaultRequestHeaders.Add("Origin", "https://untrusted.example");
        Assert.AreEqual(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/mcp", new { })).StatusCode);
    }

    [TestMethod]
    public async Task RecipeRoundTripAndPermissions()
    {
        using var owner = await Connect(TestUserId, "cooktime.write");
        var otherId = await CreateTestUserAsync("stranger");
        var name = $"MCP café {TestUserId:N}";
        var categoryId = Guid.NewGuid();
        var itemName = $"Flour {TestUserId:N}";
        try
        {
            using var stranger = await Connect(otherId, "cooktime.write");
            await using var category = DataSource.CreateCommand("INSERT INTO cooktime.categories(id,name) VALUES ($1,$2)");
            category.Parameters.AddWithValue(categoryId);
            category.Parameters.AddWithValue(name);
            await category.ExecuteNonQueryAsync();
            var create = new
            {
                name, categoryIds = new[] { categoryId }, prepMinutes = 7, cookingMinutes = 20, servings = 2, description = "A test",
                components = new[] { new { position = 0, steps = new[] { "Mix" },
                    ingredients = new[] { new { position = 0, quantity = 2, unit = "gram",
                        ingredient = new { name = itemName, isNew = true } } } } }
            };
            const string save = "create_or_update_recipe";
            var created = await Call(owner, save, new { recipe_body = create });
            Assert.IsTrue(created["created"]!.GetValue<bool>());
            var id = created["recipe_id"]!.GetValue<Guid>();
            var target = new { recipe_id = id };
            var path = "/api/multipartrecipe/" + id;
            var rest = await owner.GetFromJsonAsync<JsonObject>(path);
            Assert.AreEqual(TestUserId, rest!["owner"]!["id"]!.GetValue<Guid>());
            Assert.AreEqual(7, rest["prepMinutes"]!.GetValue<int>());
            foreach (var query in new[] { name, "café & flour", "", Guid.NewGuid().ToString() })
            {
                var list = await owner.GetFromJsonAsync<JsonObject>("/api/multipartrecipe?search=" + Uri.EscapeDataString(query));
                var results = await Call(owner, "search_recipe", new { query });
                Assert.IsTrue(JsonNode.DeepEquals(list!["results"], results["results"]));
            }

            var read = await Call(owner, "get_recipe", target);
            var body = read["recipe_body"]!;
            Assert.AreEqual(categoryId, body["categoryIds"]![0]!.GetValue<Guid>());
            Assert.AreEqual(itemName, body["components"]![0]!["ingredients"]![0]!["ingredient"]!["name"]!.ToString());
            body["name"] = name + " edited";
            await Call(owner, save, new { recipe_id = id, recipe_body = new { name = "Partial" } }, 400);
            await Call(owner, save, new { recipe_id = Guid.NewGuid(), recipe_body = body }, 404);
            await Call(stranger, save, read, 403);
            await Call(stranger, "delete_recipe", target, 403);
            Assert.AreEqual(name, (await Db.GetRecipeByIdAsync(id))!.Name);
            Assert.IsFalse((await Call(owner, save, read))["created"]!.GetValue<bool>());
            Assert.IsTrue(JsonNode.DeepEquals(read, await Call(owner, "get_recipe", target)));

            await using var grant = DataSource.CreateCommand("UPDATE cooktime.users SET roles = ARRAY['Administrator'] WHERE id = $1");
            grant.Parameters.AddWithValue(otherId);
            await grant.ExecuteNonQueryAsync();
            await Call(stranger, save, read);
            var blob = app.Services.GetRequiredService<Azure.Storage.Blobs.BlobContainerClient>().GetBlobClient($"{id}.png");
            await blob.UploadAsync(BinaryData.FromString("test"));
            await Db.CreateImageAsync(Guid.NewGuid(), blob.Uri.ToString(), id);
            await Db.CreateImageAsync(Guid.NewGuid(), "broken-url", id);
            await Call(stranger, "delete_recipe", target);
            Assert.IsFalse((await blob.ExistsAsync()).Value);
            await Call(owner, "get_recipe", target, 404);
            Assert.AreEqual(HttpStatusCode.NotFound, (await owner.GetAsync(path)).StatusCode);
        }
        finally
        {
            await DeleteTestUserAsync(otherId);
            await using var removeCategory = DataSource.CreateCommand("DELETE FROM cooktime.categories WHERE id = $1");
            removeCategory.Parameters.AddWithValue(categoryId);
            await removeCategory.ExecuteNonQueryAsync();
            await using var cleanup = DataSource.CreateCommand("DELETE FROM cooktime.ingredients WHERE name = $1 AND NOT EXISTS (SELECT 1 FROM cooktime.ingredient_requirements WHERE ingredient_id = ingredients.id)");
            cleanup.Parameters.AddWithValue(itemName);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
