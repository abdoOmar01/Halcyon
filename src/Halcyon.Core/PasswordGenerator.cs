using System.Security.Cryptography;

namespace Halcyon.Core;

/// <summary>Strong random passwords, without look-alike characters (I l 1 O 0 o) so they can be read and typed.</summary>
public static class PasswordGenerator
{
    public const string Lower = "abcdefghijkmnpqrstuvwxyz";
    public const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    public const string Digits = "23456789";
    public const string Symbols = "!#$%&*+-=?@^_~";

    /// <summary>A password of <paramref name="length"/> (8–128) with at least one character from each chosen set.</summary>
    public static string Generate(int length = 20, bool upper = true, bool digits = true, bool symbols = true)
    {
        length = Math.Clamp(length, 8, 128);
        var sets = new List<string> { Lower };
        if (upper) sets.Add(Upper);
        if (digits) sets.Add(Digits);
        if (symbols) sets.Add(Symbols);
        var all = string.Concat(sets);

        var chars = new char[length];
        for (var i = 0; i < length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        // One from each set, at distinct random places.
        var places = Enumerable.Range(0, length).OrderBy(_ => RandomNumberGenerator.GetInt32(int.MaxValue)).Take(sets.Count).ToArray();
        for (var s = 0; s < sets.Count; s++) chars[places[s]] = sets[s][RandomNumberGenerator.GetInt32(sets[s].Length)];
        return new string(chars);
    }
}
