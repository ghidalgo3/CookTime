using System.Net.Http.Json;
using CookTime.Models.Contracts;
using CookTime.Services;

namespace CookTime.Test.API;

public partial class McpTests
{
    [TestMethod]
    public async Task GroceryTotalsUseDimensionsAndKeepCheckmarks()
    {
        using var web = Website();
        var salt = await CreateTestIngredientAsync("Kosher salt");
        var pepper = await CreateTestIngredientAsync("Pepper");
        try
        {
            IngredientRequirementCreateDto Item(Guid id, double quantity, string unit) => new()
            {
                Ingredient = new() { Id = id, Name = id == salt ? "Kosher salt" : "Pepper" },
                Quantity = quantity, Unit = unit
            };
            var recipe = await Db.CreateRecipeAsync(new()
            {
                OwnerId = TestUserId, Name = "Wellington",
                Components = [
                    new() { Ingredients = [Item(salt,1,"tablespoon"), Item(pepper,3,"milliliter")] },
                    new() { Position = 1, Ingredients = [Item(salt,1,"teaspoon"), Item(pepper,.5,"teaspoon")] },
                    new() { Position = 2, Ingredients = [Item(salt,1,"teaspoon")] }
                ]
            });
            var list = await Db.CreateRecipeListAsync(new() { OwnerId = TestUserId, Name = "Groceries" });
            await Db.AddRecipeToListAsync(list, recipe, 3);
            const string path = "/api/lists/Groceries/ingredients";
            var rows = await web.GetFromJsonAsync<List<AggregatedIngredientDto>>(path);
            Assert.HasCount(2, rows!);
            var total = rows!.Single(r => r.Ingredient.Id == salt);
            Assert.AreEqual("tablespoon", total.Unit);
            Assert.AreEqual(5d, total.Quantity);
            var other = rows!.Single(r => r.Ingredient.Id == pepper);
            Assert.AreEqual("teaspoon", other.Unit);
            Assert.AreEqual(1.5 + 9 / 4.92892159375, other.Quantity, 1e-8);
            (await web.PutAsync($"{path}/{salt}", null)).EnsureSuccessStatusCode();
            (await web.PatchAsync($"/api/lists/Groceries/{recipe}?quantity=2", null)).EnsureSuccessStatusCode();
            var scaled = (await web.GetFromJsonAsync<List<AggregatedIngredientDto>>(path))!.Single(r => r.Ingredient.Id == salt);
            Assert.IsTrue(scaled.Selected);
            Assert.AreEqual(10d / 3, scaled.Quantity, 1e-10);
            Assert.HasCount(3, (await Db.GetRecipeByIdAsync(recipe))!.RecipeComponents);
        }
        finally
        {
            await DeleteTestIngredientAsync(salt);
            await DeleteTestIngredientAsync(pepper);
        }
    }
}

[TestClass]
public class GroceryUnitTests
{
    [TestMethod]
    [DataRow("cup", "tablespoon", 16d)]
    [DataRow("cup", "fluid_ounce", 8d)]
    [DataRow("pint", "cup", 2d)]
    [DataRow("quart", "pint", 2d)]
    [DataRow("gallon", "quart", 4d)]
    [DataRow("pound", "ounce", 16d)]
    public void KitchenMeasuresKeepExactRatios(string larger, string smaller, double quantity)
    {
        var item = new SimpleIngredientDto { Id = Guid.NewGuid(), Name = "Test" };
        var total = GroceryUnits.Combine([
            new() { Ingredient = item, Unit = larger, Quantity = 1 },
            new() { Ingredient = item, Unit = smaller, Quantity = quantity }
        ]).Single();
        Assert.AreEqual(larger, total.Unit);
        Assert.AreEqual(2d, total.Quantity);
    }

    [TestMethod]
    public void DifferentDimensionsAndIdenticalNamesRemainSeparate()
    {
        var flour = new SimpleIngredientDto { Id = Guid.NewGuid(), Name = "Flour" };
        AggregatedIngredientDto Item(string? unit, double quantity) => new()
            { Ingredient = flour, Unit = unit!, Quantity = quantity };
        var rows = GroceryUnits.Combine([
            Item("gram", 200), Item("milligram", 500), Item("cup", 1), Item(null, 1), Item("count", 2),
            new() { Ingredient = new() { Id = Guid.NewGuid(), Name = "Flour" }, Unit = "gram", Quantity = 25 }
        ]);
        Assert.HasCount(5, rows);
        Assert.AreEqual(200.5, rows.First().Quantity, 1e-9);
    }
}
