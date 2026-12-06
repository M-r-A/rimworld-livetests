#nullable enable
using System;

namespace LiveTests;

// Without RimWorld types, so the runner's tests compile this file too and test it outside the game.
internal static class EnumValues
{
    /// <summary>The enum a field of this type holds, a nullable one's included, or null for any other type.</summary>
    public static Type? EnumType(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        return underlying.IsEnum ? underlying : null;
    }

    /// <summary>The enum's member by its exact name. Enum.Parse would also take a number, or names joined by commas.</summary>
    public static object Member(Type enumType, string? name)
    {
        var names = Enum.GetNames(enumType);
        if (name != null && Array.IndexOf(names, name) >= 0) return Enum.Parse(enumType, name);
        throw new InvalidOperationException($"{enumType.Name} has no member {name}; it has: {string.Join(", ", names)}");
    }
}
