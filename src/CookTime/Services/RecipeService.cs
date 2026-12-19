using Azure.Storage.Blobs;
using CookTime.Models.Contracts;
using CookTime.ViewComponents;
using Npgsql;

namespace CookTime.Services;

public record RecipeActor(Guid UserId, bool IsAdministrator);
public enum RecipeWriteStatus { Success, Invalid, Missing, Forbidden }

public sealed class RecipeService(CookTimeDB cooktime, NutritionService nutrition, NpgsqlDataSource dataSource,
    ILogger<RecipeService> logger, BlobContainerClient? blobContainer = null)
{
    public async Task<RecipeActor?> GetActorAsync(Guid id)
    {
        await using var cmd = dataSource.CreateCommand("SELECT roles FROM cooktime.users WHERE id = $1");
        cmd.Parameters.AddWithValue(id);
        return await cmd.ExecuteScalarAsync() is string[] roles ? new(id, roles.Contains("Administrator")) : null;
    }

    public async Task<PagedResult<RecipeSummaryDto>> SearchAsync(string? search, int page = 1, int pageSize = 30)
    {
        List<RecipeSummaryDto> results;
        long totalCount;

        if (!string.IsNullOrWhiteSpace(search))
        {
            results = await cooktime.SearchRecipesAsync(search, pageSize, page);
            totalCount = results.Count;
        }
        else
        {
            results = await cooktime.GetRecipesAsync(pageSize, page);
            totalCount = await cooktime.GetRecipeCountAsync();
        }
        return new PagedResult<RecipeSummaryDto>
        {
            Results = results,
            CurrentPage = page,
            PageCount = (int)Math.Ceiling((double)totalCount / pageSize),
            PageSize = pageSize,
            RowCount = (int)totalCount
        };
    }

    public async Task<RecipeDetailDto?> GetAsync(Guid id)
    {
        var recipe = await cooktime.GetRecipeByIdAsync(id);
        return recipe is null ? null : await nutrition.EnrichWithDensitiesAsync(recipe);
    }

    private async Task<RecipeWriteStatus> CanEditAsync(RecipeActor actor, Guid id)
    {
        var recipe = await cooktime.GetRecipeByIdAsync(id);
        if (recipe is null) return RecipeWriteStatus.Missing;
        return recipe.Owner?.Id == actor.UserId || actor.IsAdministrator
            ? RecipeWriteStatus.Success : RecipeWriteStatus.Forbidden;
    }

    public async Task<(RecipeWriteStatus Status, Guid Id)> SaveAsync(
        RecipeActor actor, Guid? id, RecipeUpdateDto body)
    {
        if (string.IsNullOrWhiteSpace(body.Name) || body.Components is null || body.CategoryIds is null)
            return (RecipeWriteStatus.Invalid, default);
        if (id is Guid existing)
        {
            var status = await CanEditAsync(actor, existing);
            if (status != RecipeWriteStatus.Success) return (status, default);
            body.Id = existing;
            await cooktime.UpdateRecipeAsync(body);
            return (status, existing);
        }

        body.OwnerId = actor.UserId;
        return (RecipeWriteStatus.Success, await cooktime.CreateRecipeAsync(body));
    }

    public async Task<RecipeWriteStatus> DeleteAsync(RecipeActor actor, Guid recipeId)
    {
        var status = await CanEditAsync(actor, recipeId);
        if (status != RecipeWriteStatus.Success) return status;
        if (blobContainer != null)
            await DeleteImagesAsync(recipeId, blobContainer);
        await cooktime.DeleteRecipeAsync(recipeId);
        return RecipeWriteStatus.Success;
    }

    private async Task DeleteImagesAsync(Guid recipeId, BlobContainerClient container)
    {
        var images = await cooktime.GetImagesByRecipeIdAsync(recipeId);
        foreach (var image in images)
        {
            try
            {
                // Extract blob name from URL (last segment of the path)
                var uri = new Uri(image.Url);
                var blobName = uri.Segments.LastOrDefault()?.TrimStart('/');
                if (!string.IsNullOrEmpty(blobName))
                {
                    var blobClient = container.GetBlobClient(blobName);
                    await blobClient.DeleteIfExistsAsync();
                    logger.LogInformation("Deleted image blob {BlobName} for recipe {RecipeId}", blobName, recipeId);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete image blob for recipe {RecipeId}", recipeId);
                // Continue deleting other images even if one fails
            }
        }
    }
}
