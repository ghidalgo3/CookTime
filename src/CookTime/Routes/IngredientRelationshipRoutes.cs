using CookTime.Services;
using CookTime.Models.Contracts;

namespace CookTime.Routes;

public static class IngredientRelationshipRoutes
{
    // The authenticated group resolves the session. The service rechecks the current DB role.
    public static RouteGroupBuilder MapIngredientRelationships(this RouteGroupBuilder group)
    {
        static Guid Actor(HttpContext context) => (Guid)context.Items["UserId"]!;
        const string path = "/ingredient/relationships";
        group.MapGet(path, async (HttpContext context, IngredientCuration service, string? query, bool unlinkedOnly = false, int offset = 0) =>
            (await service.SearchAsync(Actor(context), query, unlinkedOnly, offset)).Http());
        group.MapGet(path + "/{ingredientId:guid}", async (HttpContext context, IngredientCuration service, Guid ingredientId) =>
            (await service.GetAsync(Actor(context), ingredientId)).Http());
        group.MapPut(path + "/{ingredientId:guid}", async (HttpContext context, IngredientCuration service,
            Guid ingredientId, IngredientRelationshipBody body) =>
            (await service.SaveAsync(Actor(context), ingredientId, body)).Http());
        group.MapDelete(path + "/{ingredientId:guid}", async (HttpContext context, IngredientCuration service,
            Guid ingredientId, Guid expectedRevision) =>
            (await service.DeleteAsync(Actor(context), ingredientId, expectedRevision)).Http());
        group.MapGet("/nutrition/search", async (HttpContext context, IngredientCuration service, string? query, string? dataset) =>
            (await service.SearchNutritionAsync(Actor(context), query, dataset)).Http());
        group.MapPost("/ingredient/internalupdate", async (HttpContext context, IngredientCuration service, IngredientInternalUpdateDto update) =>
            (await service.UpdateAdminIngredientAsync(Actor(context), update)).Http());
        const string nutrition = "/ingredient/{ingredientId:guid}/nutrition";
        group.MapGet(nutrition, async (HttpContext context, IngredientCuration service, Guid ingredientId) =>
            (await service.GetNutritionAsync(Actor(context), ingredientId)).Http());
        group.MapPut(nutrition, async (HttpContext context, IngredientCuration service, Guid ingredientId, NutritionLinkBody link) =>
            (await service.SetNutritionAsync(Actor(context), ingredientId, link)).Http());
        group.MapDelete(nutrition, async (HttpContext context, IngredientCuration service, Guid ingredientId, Guid expectedNutritionFactsId) =>
            (await service.UnlinkNutritionAsync(Actor(context), ingredientId, expectedNutritionFactsId)).Http());
        return group;
    }
}
