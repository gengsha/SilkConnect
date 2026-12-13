using System;

namespace SilkConnect;

// One cursor per lookup. Only equal names consume the current sibling ordinal.
internal ref struct IndexedPath
{
    private ReadOnlySpan<char> rest;
    private ReadOnlySpan<char> name;
    private int remaining;
    internal ReadOnlySpan<char> Segment { get; private set; }
    internal bool HasNext => !rest.IsEmpty;

    internal IndexedPath(ReadOnlySpan<char> path) : this() => rest = path;

    internal bool Read()
    {
        bool root = Segment.IsEmpty;
        int slash = rest.IndexOf('/');
        if (rest.IsEmpty || slash == rest.Length - 1) return false;
        Segment = slash < 0 ? rest : rest.Slice(0, slash);
        rest = slash < 0 ? default : rest.Slice(slash + 1);
        int bracket = Segment.LastIndexOf('[');
        if (bracket < 0 || Segment[Segment.Length - 1] != ']') return false;
        name = Segment.Slice(0, bracket);
        var digits = Segment.Slice(bracket + 1, Segment.Length - bracket - 2);
        // The root used to be compared to PathOf verbatim. Child indices used TryParse.
        if (root)
        {
            if (digits.Length > 1 && digits[0] == '0') return false;
            foreach (char digit in digits) if (digit < '0' || digit > '9') return false;
        }
        return int.TryParse(digits, out remaining) && remaining >= 0;
    }

    internal bool SameName(string candidate) => name.SequenceEqual(candidate.AsSpan());
    internal bool MatchNext(string candidate) => SameName(candidate) && remaining-- == 0;

    // The caller supplies only scenes reached through the active scene's loaders.
    internal static ReadOnlySpan<char> InScene(string path, string? additiveScene)
    {
        if (additiveScene == null) return path.AsSpan();
        const string prefix = "$scene:";
        if (!path.StartsWith(prefix, StringComparison.Ordinal)) return default;
        var suffix = path.AsSpan(prefix.Length);
        int length = additiveScene.Length;
        return suffix.Length > length && suffix[length] == '/' && suffix.Slice(0, length).SequenceEqual(additiveScene.AsSpan())
            ? suffix.Slice(length + 1) : default;
    }
}
