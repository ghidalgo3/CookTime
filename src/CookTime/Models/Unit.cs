namespace CookTime.Models;

public enum Unit
{
    // Volumetric Units
    Tablespoon = 100,
    Teaspoon = 101,
    Milliliter = 102,
    Cup = 103,
    Fluid_Ounce = 104,
    Pint = 105,
    Quart = 106,
    Gallon = 107,
    Liter = 108,

    // Count
    Count = 1000,

    // Mass
    Ounce = 2000,
    Pound = 2001,
    Milligram = 2002,
    Gram = 2003,
    Kilogram = 2004
}

public static class UnitExtension
{

    public static string SIType(this Unit value) => value.IsMass() ? "weight" : value.IsVolume() ? "volume" : "count";

    public static bool IsMass(this Unit value)
    {
        return (int)value >= 2000;
    }

    public static bool IsVolume(this Unit value)
    {
        return (int)value < 1000;
    }

    public static bool IsCount(this Unit value)
    {
        return (int)value < 2000 && (int)value >= 1000;
    }

    public static double GetSIValue(this Unit Unit)
    {
        // US customary volume measures share a single definition to preserve exact kitchen ratios.
        const double gallonLiters = 3.785411784;
        const double poundKg = 0.45359237;
        return Unit switch
        {
            // Volume
            Unit.Tablespoon => gallonLiters / 256,
            Unit.Teaspoon => gallonLiters / 768,
            Unit.Milliliter => 0.001,
            Unit.Cup => gallonLiters / 16,
            Unit.Fluid_Ounce => gallonLiters / 128,
            Unit.Pint => gallonLiters / 8,
            Unit.Quart => gallonLiters / 4,
            Unit.Gallon => gallonLiters,
            Unit.Liter => 1.0,
            // Count
            Unit.Count => 1.0,
            // Weight
            Unit.Ounce => poundKg / 16,
            Unit.Pound => poundKg,
            Unit.Milligram => 0.000001,
            Unit.Gram => 0.001,
            Unit.Kilogram => 1.0,
            _ => throw new ArgumentOutOfRangeException(nameof(Unit), "Unknown unit name"),
        };
    }
}