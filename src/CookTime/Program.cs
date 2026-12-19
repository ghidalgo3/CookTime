using CookTime.Mcp;

using System.Security.Claims;
using Azure.Identity;
using Azure.Storage.Blobs;
using CookTime.Models;
using CookTime.Models.Contracts;
using CookTime.Routes;
using CookTime.Services;
using CookTime.ViewComponents;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

if (!builder.Environment.IsDevelopment())
{
    var keyVaultName = builder.Configuration["KeyVaultName"];
    if (!string.IsNullOrEmpty(keyVaultName))
    {
        builder.Configuration.AddAzureKeyVault(
            new Uri($"https://{keyVaultName}.vault.azure.net/"),
            new DefaultAzureCredential());
    }
}

var connectionString = builder.Configuration.GetConnectionString("Postgres")!;
builder.Services.AddSingleton(NpgsqlDataSource.Create(connectionString));
builder.Services.AddSingleton<CookTimeDB>();
builder.Services.AddSingleton<RecipeService>();
builder.Services.AddSingleton<RecommendationService>();
builder.Services.AddSingleton<NutritionService>();
builder.Services.AddSingleton<AIRecipeService>();
builder.Services.AddMemoryCache();

// Azure Blob Storage
var blobConnectionString = builder.Configuration.GetConnectionString("AzureBlobStorage");
if (!string.IsNullOrEmpty(blobConnectionString))
{
    var blobServiceClient = new BlobServiceClient(blobConnectionString);
    var blobContainer = blobServiceClient.GetBlobContainerClient("images");
    builder.Services.AddSingleton(blobContainer);
}

builder.Services.AddGoogleAuthentication(builder.Configuration);
builder.Services.AddOpenApi();
var mcpEnabled = builder.AddCookTimeMcp();

// Health checks for DB and Blob storage using built-in AddCheck
builder.Services.AddHealthChecks()
    .AddCheck("postgres", () =>
    {
        try
        {
            using var conn = new NpgsqlConnection(connectionString);
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1";
            cmd.ExecuteScalar();
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy(ex.Message);
        }
    })
    .AddCheck("blob-storage", () =>
    {
        if (string.IsNullOrEmpty(blobConnectionString))
        {
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Degraded("Blob storage not configured");
        }
        try
        {
            var client = new BlobServiceClient(blobConnectionString);
            var container = client.GetBlobContainerClient("images");
            container.Exists();
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Unhealthy(ex.Message);
        }
    });

var app = builder.Build();



// Must be first middleware for OAuth to work correctly behind proxy/Docker
app.UseForwardedHeaders();

app.MapHealthChecks("/health");

app.MapGet("/api/category/list", () => Constants.DefaultCategories);
app.MapGet("/api/recipe/tags", async (CookTimeDB cooktime, string? query) =>
{
    if (string.IsNullOrWhiteSpace(query))
    {
        return await cooktime.GetAllCategoriesWithIdsAsync();
    }
    return await cooktime.SearchCategoriesAsync(query);
});
app.MapGet("/api/recipe/ingredients", async (CookTimeDB cooktime, string? name) =>
{
    if (string.IsNullOrWhiteSpace(name))
    {
        return Results.Ok(Array.Empty<IngredientAutosuggestDto>());
    }
    var results = await cooktime.SearchIngredientsAsync(name);
    return Results.Ok(results);
});
app.MapGet("/api/multipartrecipe", (RecipeService recipes, string? search, int page = 1, int pageSize = 30) =>
    recipes.SearchAsync(search, page, pageSize));

// Public list viewing - returns list if user owns it OR if it's public
// Supports lookup by: GUID id, slug, or list name (for authenticated users)
app.MapGet("/api/lists/{listName}", async (HttpContext context, CookTimeDB cooktime, string listName) =>
{
    // Try to get the authenticated user ID (may be null if not authenticated)
    Guid? userId = null;
    var userIdClaim = context.User.FindFirst("db_user_id")?.Value;
    if (userIdClaim != null && Guid.TryParse(userIdClaim, out var parsedUserId))
    {
        userId = parsedUserId;
    }

    // Try to parse as GUID first for listId lookup
    if (Guid.TryParse(listName, out var listId))
    {
        var listById = await cooktime.GetRecipeListWithRecipesAsync(listId);
        if (listById == null)
        {
            return Results.NotFound();
        }
        // Allow access if user owns it OR if it's public
        if (listById.OwnerId == userId || listById.IsPublic)
        {
            return Results.Ok(listById);
        }
        return Results.NotFound();
    }

    // Try to lookup by slug (works for public lists or owned lists)
    var listBySlug = await cooktime.GetRecipeListBySlugAsync(listName);
    if (listBySlug != null)
    {
        // Allow access if user owns it OR if it's public
        if (listBySlug.OwnerId == userId || listBySlug.IsPublic)
        {
            return Results.Ok(listBySlug);
        }
        return Results.NotFound();
    }

    // Otherwise filter by name (only works for authenticated users looking up their own lists)
    if (userId == null)
    {
        return Results.NotFound();
    }

    var lists = await cooktime.GetRecipeListsAsync(userId.Value, filter: listName);
    if (lists.Count == 0)
    {
        return Results.NotFound();
    }

    var listWithRecipes = await cooktime.GetRecipeListWithRecipesAsync(lists[0].Id);
    return Results.Ok(listWithRecipes);
});

app.MapGet("/api/multipartrecipe/new", async (CookTimeDB cooktime) =>
{
    return await cooktime.GetNewRecipesAsync();
});
app.MapGet("/api/multipartrecipe/featured", async (CookTimeDB cooktime) =>
{
    return await cooktime.GetFeaturedRecipesAsync();
});
app.MapGet("/api/multipartrecipe/{id:guid}/recommendations", async (HttpContext context, RecommendationService recommendations, Guid id, int limit = 6) =>
{
    Guid? userId = null;
    var userIdClaim = context.User.FindFirst("db_user_id")?.Value;
    if (userIdClaim != null && Guid.TryParse(userIdClaim, out var parsedUserId))
    {
        userId = parsedUserId;
    }

    var result = await recommendations.GetRecommendationsAsync(id, userId, Math.Clamp(limit, 1, 24));
    return result == null ? Results.NotFound() : Results.Ok(result);
});
app.MapGet("/api/multipartrecipe/{id:guid}", async (RecipeService recipes, Guid id) =>
{
    var recipe = await recipes.GetAsync(id);
    return recipe is null ? Results.NotFound() : Results.Ok(recipe);
});

app.MapGet("/api/multipartrecipe/{id:guid}/reviews", async (CookTimeDB cooktime, Guid id) =>
{
    var reviews = await cooktime.GetReviewsByRecipeIdAsync(id);
    return Results.Ok(reviews);
});

app.MapGet("/api/multipartrecipe/{id:guid}/images", async (CookTimeDB cooktime, Guid id) =>
{
    var images = await cooktime.GetImagesByRecipeIdAsync(id);
    return Results.Ok(images);
});

app.MapGet("/api/multipartrecipe/{id:guid}/nutritionData", async (NutritionService nutrition, Guid id) =>
{
    var nutritionFacts = await nutrition.GetRecipeNutritionFactsAsync(id);
    if (nutritionFacts == null)
    {
        return Results.NotFound();
    }
    return Results.Ok(nutritionFacts);
});

// Admin-only routes (require Administrator role)
var adminApi = app.MapGroup("/api")
    .AddEndpointFilter(async (context, next) =>
    {
        var httpContext = context.HttpContext;
        if (!httpContext.User.IsInRole("Administrator"))
        {
            return Results.Forbid();
        }
        return await next(context);
    })
    .MapAdminRoutes();

var authenticatedApi = app.MapGroup("/api")
    .AddEndpointFilter(async (context, next) =>
    {
        var httpContext = context.HttpContext;
        var userIdClaim = httpContext.User.FindFirst("db_user_id")?.Value;
        if (userIdClaim == null || !Guid.TryParse(userIdClaim, out var userId))
        {
            return Results.Unauthorized();
        }
        httpContext.Items["UserId"] = userId;
        return await next(context);
    })
    .MapListRoutes()
    .MapRecipeGenerationRoutes();

authenticatedApi.MapGet("/multipartrecipe/mine", async (HttpContext context, CookTimeDB cooktime, int page = 1, int pageSize = 30) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    var recipes = await cooktime.GetRecipesByUserAsync(userId, pageSize, page);
    return Results.Ok(new PagedResult<RecipeSummaryDto>
    {
        Results = recipes,
        CurrentPage = page,
        PageCount = (int)Math.Ceiling((double)recipes.Count / pageSize),
        PageSize = pageSize,
        RowCount = recipes.Count
    });
});

authenticatedApi.MapGet("/multipartrecipe/{recipeId:guid}/cook-history", async (HttpContext context, CookTimeDB cooktime, Guid recipeId) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    var history = await cooktime.GetCookHistoryAsync(userId, recipeId);
    return Results.Ok(history);
});

authenticatedApi.MapGet("/cook-history", async (HttpContext context, CookTimeDB cooktime) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    var history = await cooktime.GetCookHistoryAsync(userId);
    return Results.Ok(history);
});

authenticatedApi.MapPost("/multipartrecipe/{recipeId:guid}/cook-history", async (HttpContext context, CookTimeDB cooktime, Guid recipeId) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    CookHistoryUpsertRequest? request = null;
    if (context.Request.ContentLength is > 0)
    {
        request = await context.Request.ReadFromJsonAsync<CookHistoryUpsertRequest>();
    }

    try
    {
        var cookEvent = await cooktime.CreateCookHistoryEventAsync(userId, recipeId, request?.CookedAt);
        return Results.Created($"/api/cook-history/{cookEvent.Id}", cookEvent);
    }
    catch (Npgsql.PostgresException ex) when (ex.Message.Contains("not found"))
    {
        return Results.NotFound();
    }
});

authenticatedApi.MapPatch("/cook-history/{eventId:guid}", async (HttpContext context, CookTimeDB cooktime, Guid eventId, CookHistoryUpsertRequest request) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    if (request.CookedAt == null)
    {
        return Results.BadRequest(new { error = "cookedAt is required" });
    }

    try
    {
        var cookEvent = await cooktime.UpdateCookHistoryEventAsync(userId, eventId, request.CookedAt.Value);
        if (cookEvent == null)
        {
            return Results.NotFound();
        }
        return Results.Ok(cookEvent);
    }
    catch (Npgsql.PostgresException ex) when (ex.Message.Contains("not found"))
    {
        return Results.NotFound();
    }
});

authenticatedApi.MapDelete("/cook-history/{eventId:guid}", async (HttpContext context, CookTimeDB cooktime, Guid eventId) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    try
    {
        await cooktime.DeleteCookHistoryEventAsync(userId, eventId);
        return Results.NoContent();
    }
    catch (Npgsql.PostgresException ex) when (ex.Message.Contains("not found"))
    {
        return Results.NotFound();
    }
});

static RecipeActor CurrentActor(HttpContext context) =>
    new((Guid)context.Items["UserId"]!, context.User.IsInRole("Administrator"));

static IResult WriteResult(RecipeWriteStatus status, IResult success) => status switch
{
    RecipeWriteStatus.Success => success,
    RecipeWriteStatus.Missing => Results.NotFound(),
    RecipeWriteStatus.Forbidden => Results.StatusCode(403),
    _ => Results.BadRequest()
};

authenticatedApi.MapPost("/multipartrecipe/create", async (HttpContext context, RecipeService recipes, RecipeCreateRequest request) =>
{
    var (status, id) = await recipes.SaveAsync(CurrentActor(context), null, new() { Name = request.Name });
    return WriteResult(status, Results.Ok(new { id }));
});

authenticatedApi.MapPut("/multipartrecipe/{recipeId:guid}", async (HttpContext context, RecipeService recipes, Guid recipeId, RecipeUpdateDto recipe) =>
{
    var (status, _) = await recipes.SaveAsync(CurrentActor(context), recipeId, recipe);
    return WriteResult(status, Results.Ok());
});

authenticatedApi.MapDelete("/multipartrecipe/{recipeId:guid}", async (HttpContext context, RecipeService recipes, Guid recipeId) =>
    WriteResult(await recipes.DeleteAsync(CurrentActor(context), recipeId), Results.NoContent()));

authenticatedApi.MapPut("/multipartrecipe/{recipeId:guid}/image", async (
    HttpContext context,
    CookTimeDB cooktime,
    BlobContainerClient blobContainer,
    ILogger<Program> logger,
    Guid recipeId) =>
{
    var userId = (Guid)context.Items["UserId"]!;

    // Verify the user owns this recipe or is an administrator
    var existingRecipe = await cooktime.GetRecipeByIdAsync(recipeId);
    if (existingRecipe == null)
    {
        return Results.NotFound();
    }
    var isAdmin = context.User.IsInRole("Administrator");
    if (existingRecipe.Owner?.Id != userId && !isAdmin)
    {
        return Results.Forbid();
    }

    // Parse multipart form data
    var form = await context.Request.ReadFormAsync();
    var file = form.Files.GetFile("files");
    if (file == null || file.Length == 0)
    {
        return Results.BadRequest(new { error = "No file provided" });
    }

    // Validate file type
    var allowedTypes = new[] { "image/jpeg", "image/png", "image/webp" };
    if (!allowedTypes.Contains(file.ContentType))
    {
        return Results.BadRequest(new { error = "Invalid file type. Allowed: JPEG, PNG, WebP" });
    }

    // Validate file size (5MB max)
    if (file.Length > 5 * 1024 * 1024)
    {
        return Results.BadRequest(new { error = "File too large. Maximum size is 5MB" });
    }

    try
    {
        // Generate unique blob name
        var imageId = Guid.NewGuid();
        var extension = Path.GetExtension(file.FileName);
        if (string.IsNullOrEmpty(extension))
        {
            extension = file.ContentType switch
            {
                "image/jpeg" => ".jpg",
                "image/png" => ".png",
                "image/webp" => ".webp",
                _ => ".jpg"
            };
        }
        var blobName = $"{imageId}{extension}";

        // Upload to blob storage
        var blobClient = blobContainer.GetBlobClient(blobName);
        await using var stream = file.OpenReadStream();
        await blobClient.UploadAsync(stream, overwrite: true);

        // Get the storage URL (replace azurite with localhost for local dev)
        var storageUrl = blobClient.Uri.ToString().Replace("azurite", "localhost");

        // Check image limit (max 10 images per recipe)
        var currentImageCount = await cooktime.GetRecipeImageCountAsync(recipeId);
        if (currentImageCount >= 10)
        {
            return Results.BadRequest(new { error = "Maximum of 10 images per recipe" });
        }

        // Create image record in database
        await cooktime.CreateImageAsync(imageId, storageUrl, recipeId);

        logger.LogInformation("Uploaded image {ImageId} for recipe {RecipeId}", imageId, recipeId);
        return Results.Ok(new { id = imageId, url = storageUrl });
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to upload image for recipe {RecipeId}", recipeId);
        return Results.Problem("Failed to upload image");
    }
}).DisableAntiforgery();

// Delete a single image from a recipe
authenticatedApi.MapDelete("/multipartrecipe/{recipeId:guid}/images/{imageId:guid}", async (
    HttpContext context,
    CookTimeDB cooktime,
    BlobContainerClient blobContainer,
    ILogger<Program> logger,
    Guid recipeId,
    Guid imageId) =>
{
    var userId = (Guid)context.Items["UserId"]!;

    // Verify the user owns this recipe or is an administrator
    var existingRecipe = await cooktime.GetRecipeByIdAsync(recipeId);
    if (existingRecipe == null)
    {
        return Results.NotFound();
    }
    var isAdmin = context.User.IsInRole("Administrator");
    if (existingRecipe.Owner?.Id != userId && !isAdmin)
    {
        return Results.Forbid();
    }

    // Get the image info to delete from blob storage
    var imageInfo = await cooktime.GetImageInfoAsync(imageId);
    if (imageInfo == null)
    {
        return Results.NotFound();
    }

    // Verify the image belongs to this recipe
    if (imageInfo.RecipeId != recipeId)
    {
        return Results.BadRequest(new { error = "Image does not belong to this recipe" });
    }

    try
    {
        // Delete from blob storage
        var uri = new Uri(imageInfo.Url);
        var blobName = uri.Segments.LastOrDefault()?.TrimStart('/');
        if (!string.IsNullOrEmpty(blobName))
        {
            var blobClient = blobContainer.GetBlobClient(blobName);
            await blobClient.DeleteIfExistsAsync();
            logger.LogInformation("Deleted image blob {BlobName} for recipe {RecipeId}", blobName, recipeId);
        }

        // Delete from database
        await cooktime.DeleteImageAsync(imageId);
        logger.LogInformation("Deleted image {ImageId} from recipe {RecipeId}", imageId, recipeId);
        return Results.NoContent();
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to delete image {ImageId} for recipe {RecipeId}", imageId, recipeId);
        return Results.Problem("Failed to delete image");
    }
});

// Reorder images for a recipe
authenticatedApi.MapPut("/multipartrecipe/{recipeId:guid}/images/reorder", async (
    HttpContext context,
    CookTimeDB cooktime,
    ILogger<Program> logger,
    Guid recipeId,
    ImageReorderRequest request) =>
{
    var userId = (Guid)context.Items["UserId"]!;

    // Verify the user owns this recipe or is an administrator
    var existingRecipe = await cooktime.GetRecipeByIdAsync(recipeId);
    if (existingRecipe == null)
    {
        return Results.NotFound();
    }
    var isAdmin = context.User.IsInRole("Administrator");
    if (existingRecipe.Owner?.Id != userId && !isAdmin)
    {
        return Results.Forbid();
    }

    try
    {
        await cooktime.ReorderRecipeImagesAsync(recipeId, request.ImageIds);
        logger.LogInformation("Reordered images for recipe {RecipeId}", recipeId);
        return Results.NoContent();
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Failed to reorder images for recipe {RecipeId}", recipeId);
        return Results.Problem("Failed to reorder images");
    }
});

authenticatedApi.MapPut("/multipartrecipe/{recipeId:guid}/review", async (HttpContext context, CookTimeDB cooktime, Guid recipeId, ReviewCreateRequest request) =>
{
    var userId = (Guid)context.Items["UserId"]!;
    var reviewId = await cooktime.CreateReviewAsync(recipeId, userId, request.Rating, request.Text);
    return Results.Ok(new { id = reviewId });
});

app.MapGet("/api/recipe/units", () =>
{
    var allUnits = Enum.GetValues<Unit>();
    var body = allUnits.Select(unit =>
    {
        string siType = "count";
        if ((int)unit < 1000)
        {
            siType = "volume";
        }
        else if ((int)unit >= 2000)
        {
            siType = "weight";
        }
        return new
        {
            Name = unit.ToString().ToLowerInvariant(),
            SIType = siType,
            siValue = unit.GetSIValue()
        };
    });
    return body;
});
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/openapi/v1.json", "CookTime API");
    });
}

app.UseStaticFiles();
app.MapGoogleAuthEndpoints();
if (mcpEnabled)
{
    app.UseMcpSecurity();
    app.UseAuthorization();
    app.MapOAuthEndpoints();
}
app.MapMcpEndpoints(mcpEnabled);
// Sitemap for search engine indexing - must be before fallback
app.MapSitemapRoutes();

// SPA fallback - serve index.html for any unmatched routes
app.MapFallbackToFile("index.html");

using (var scope = app.Services.CreateScope())
{
    var dataSource = scope.ServiceProvider.GetRequiredService<NpgsqlDataSource>();
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    Migrations.RunMigrations(logger, dataSource);

    // Ensure blob container exists
    var blobContainer = scope.ServiceProvider.GetService<BlobContainerClient>();
    if (blobContainer != null)
    {
        await blobContainer.CreateIfNotExistsAsync(Azure.Storage.Blobs.Models.PublicAccessType.Blob);
    }

    // await Loader.LoadAsync(dataSource, blobContainer, builder.Environment.ContentRootPath);
}
if (mcpEnabled) await app.InitializeMcpAsync();
app.Run();

public partial class Program { }
