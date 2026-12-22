namespace Everest.Core;

/// <summary>Sustituye a las expresiones de colección que el compilador había convertido en tipos internos.</summary>
public static class Lista
{
    public static IReadOnlyList<T> De<T>(params T[] items) => Array.AsReadOnly(items);
    public static IReadOnlyList<T> De<T>(List<T> items) => items.AsReadOnly();
}
