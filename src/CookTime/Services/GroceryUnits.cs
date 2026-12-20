using CookTime.Models;
using CookTime.Models.Contracts;

namespace CookTime.Services;

public static class GroceryUnits
{
    // SQL has already scaled the requirements and grouped by exact unit.
    // Missing measurements must not become counts. Never infer a density.
    public static List<AggregatedIngredientDto> Combine(IEnumerable<AggregatedIngredientDto> rows)
    {
        var groups = rows.Select(row => (Row: row, Unit: Parse(row.Unit)))
            .GroupBy(x => (x.Row.Ingredient.Id, Dimension: x.Unit?.SIType() ?? x.Row.Unit));
        var result = new List<AggregatedIngredientDto>();
        foreach (var group in groups)
        {
            if (group.Count() == 1 || group.First().Unit is null)
            {
                result.AddRange(group.Select(x => x.Row));
                continue;
            }

            var total = group.Sum(x => x.Row.Quantity * x.Unit!.Value.GetSIValue());
            // Prefer a familiar source unit that doesn't turn a small amount into a tiny fraction.
            var ordered = group.OrderBy(x => x.Unit!.Value.GetSIValue()).ToArray();
            var target = ordered.LastOrDefault(x => x.Unit!.Value.GetSIValue() <= total);
            if (target.Unit is null) target = ordered[0];
            var quantity = total / target.Unit!.Value.GetSIValue();
            result.Add(new AggregatedIngredientDto
            {
                Ingredient = target.Row.Ingredient,
                Unit = target.Row.Unit,
                Quantity = Math.Abs(quantity - Math.Round(quantity)) < 1e-10 ? Math.Round(quantity) : quantity,
                Selected = target.Row.Selected
            });
        }
        return result;
    }

    private static Unit? Parse(string? name) =>
        Enum.TryParse<Unit>(name, true, out var unit) && Enum.IsDefined(unit) ? unit : null;
}
