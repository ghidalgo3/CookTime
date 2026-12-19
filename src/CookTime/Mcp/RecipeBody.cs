using CookTime.Models.Contracts;

namespace CookTime.Mcp;

// Keep the editable projection independent of owner, reviews and computed nutrition.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecipeBody(
    [property: JsonRequired] string Name,
    string? Description = null, string? Source = null,
    double? PrepMinutes = null, double? CookingMinutes = null,
    int? Servings = null, int? Calories = null,
    RecipePart[]? Components = null, Guid[]? CategoryIds = null)
{
    public static RecipeBody From(RecipeDetailDto recipe) => new(
        recipe.Name, recipe.Description, recipe.Source, recipe.PrepMinutes, recipe.CooktimeMinutes,
        recipe.ServingsProduced, recipe.CaloriesPerServing,
        recipe.RecipeComponents.Select(c => new RecipePart(c.Position, c.Steps?.ToArray() ?? [],
            c.Ingredients.Select(i => new RecipeItem(i.Position, i.Quantity ?? throw new InvalidDataException(),
                new Ingredient(i.Ingredient?.Name ?? throw new InvalidDataException(), i.Ingredient.Id),
                i.Unit, i.Text)).ToArray(), c.Name)).ToArray(),
        recipe.Categories.Select(c => c.Id).ToArray());

    // Missing and explicitly null fields deserialize identically. Reject incomplete
    // replacements before the SQL function rebuilds the component collections.
    public bool IsComplete(JsonElement raw)
    {
        string[] fields = ["name", "description", "source", "prepMinutes", "cookingMinutes", "servings", "calories"];
        if (Components is null || CategoryIds is null || raw.ValueKind != JsonValueKind.Object ||
            fields.Any(f => !raw.TryGetProperty(f, out _)) ||
            !raw.TryGetProperty("components", out var parts) || parts.ValueKind != JsonValueKind.Array)
            return false;
        foreach (var part in parts.EnumerateArray())
        {
            if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("name", out _) ||
                !part.TryGetProperty("ingredients", out var items) || items.ValueKind != JsonValueKind.Array)
                return false;
            foreach (var item in items.EnumerateArray())
                if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("unit", out _) ||
                    !item.TryGetProperty("text", out _)) return false;
        }
        return true;
    }

    public RecipeUpdateDto ToDto()
    {
        if (CategoryIds?.Contains(Guid.Empty) == true)
            throw new ValidationException("Category IDs must be nonempty UUIDs.");
        return new()
        {
            Name = Name, Description = Description, Source = Source, PrepMinutes = PrepMinutes,
            CookingMinutes = CookingMinutes, Servings = Servings, Calories = Calories,
            CategoryIds = [.. CategoryIds ?? []],
            Components = (Components ?? []).Select(c => c?.ToDto()
                ?? throw new ValidationException("Invalid component.")).ToList()
        };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecipePart([property: JsonRequired] int Position, [property: JsonRequired] string[] Steps,
    [property: JsonRequired] RecipeItem[] Ingredients, string? Name = null)
{
    public ComponentCreateDto ToDto()
    {
        if (Steps is null || Ingredients is null || Steps.Any(s => s is null))
            throw new ValidationException("Supply steps and ingredients arrays for each component.");
        return new()
        {
            Name = Name, Position = Position, Steps = [.. Steps],
            Ingredients = Ingredients.Select(i => i?.ToDto()
                ?? throw new ValidationException("Invalid ingredient requirement.")).ToList()
        };
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Ingredient([property: JsonRequired] string Name, Guid? Id = null, bool IsNew = false);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecipeItem([property: JsonRequired] int Position, [property: JsonRequired] double Quantity,
    [property: JsonRequired] Ingredient Ingredient, string? Unit = null, string? Text = null)
{
    public IngredientRequirementCreateDto ToDto()
    {
        if (Ingredient is null || string.IsNullOrWhiteSpace(Ingredient.Name) ||
            Ingredient.Id == Guid.Empty || Ingredient.IsNew == Ingredient.Id.HasValue)
            throw new ValidationException("Supply an ingredient name with either its ID or isNew=true.");
        return new()
        {
            Id = Guid.NewGuid(), Position = Position, Quantity = Quantity, Unit = Unit, Text = Text,
            Ingredient = new()
            {
                Name = Ingredient.Name, Id = Ingredient.Id ?? Guid.NewGuid(), IsNew = Ingredient.IsNew
            }
        };
    }
}
