namespace VisionNodes.Core.Registry;

/// <summary>
/// Ranks node types for a typed query - the search behind "quick add" (Space on the canvas).
/// </summary>
/// <remarks>
/// <para>
/// Every WORD of the query has to match the node somewhere (name, initials, category, type id or
/// description), so "blur med" finds "Median blur" but not "Gaussian blur". Each word scores by WHERE it
/// matched - the start of the name counts most, a hit somewhere in the description least - and the node's
/// score is the sum. Ties keep the order the candidates came in (the registry order: by category, name).
/// </para>
/// <para>
/// Lives in Core (not in the ViewModel) because it is plain logic on descriptors: testable without any UI,
/// and reusable later (e.g. a command line "visionnodes nodes --search blur").
/// </para>
/// </remarks>
public static class NodeSearch
{
    // Score of one query word, by where it matched (the best place counts).
    private const int NameStart = 100;   // "gaus"  -> "Gaussian blur"
    private const int Initials = 90;     // "nlm"   -> "Denoise (non-local means)" ... "cc" -> "Connected components"
    private const int WordStart = 80;    // "blur"  -> "Median blur"
    private const int NameInside = 50;   // "shold" -> "Threshold"
    private const int CategoryHit = 30;  // "morph" -> everything in "Morphology"
    private const int TypeIdHit = 25;    // "nlm"   -> "noise.denoise-nlm"
    private const int DescriptionHit = 10;

    // Separators between words of a name: "Denoise (non-local means)" -> denoise, non, local, means.
    private static readonly char[] WordSeparators = [' ', '-', '(', ')', '/', '&', ',', '.', '_'];

    /// <summary>
    /// The candidates that match <paramref name="query"/>, best first. An empty query matches everything,
    /// in the original order.
    /// </summary>
    public static IReadOnlyList<NodeDescriptor> Rank(IEnumerable<NodeDescriptor> candidates, string? query)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        string[] words = Words(query);
        if (words.Length == 0)
        {
            return candidates.ToList();
        }
        // Select with an index: OrderBy is a STABLE sort, but ThenBy(index) makes the tie rule explicit.
        return candidates
            .Select((descriptor, index) => (descriptor, index, score: Score(descriptor, words)))
            .Where(x => x.score > 0)
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .Select(x => x.descriptor)
            .ToList();
    }

    /// <summary>The score of one node for the (already split, lower-case) query words; 0 = no match.</summary>
    public static int Score(NodeDescriptor descriptor, IReadOnlyList<string> words)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        int total = 0;
        foreach (string word in words)
        {
            int best = ScoreWord(descriptor, word);
            if (best == 0)
            {
                return 0; // every word has to match somewhere
            }
            total += best;
        }
        return total;
    }

    /// <summary>Splits a query into lower-case words ("  Gaussian   BLUR " -> ["gaussian", "blur"]).</summary>
    public static string[] Words(string? query) =>
        (query ?? "").ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);

    private static int ScoreWord(NodeDescriptor descriptor, string word)
    {
        string name = descriptor.DisplayName.ToLowerInvariant();
        string[] nameWords = name.Split(WordSeparators, StringSplitOptions.RemoveEmptyEntries);

        if (name.StartsWith(word, StringComparison.Ordinal))
        {
            return NameStart;
        }
        // Initials need two letters at least: one letter would match half of the palette.
        if (word.Length >= 2 && InitialsContain(nameWords, word))
        {
            return Initials;
        }
        if (nameWords.Any(w => w.StartsWith(word, StringComparison.Ordinal)))
        {
            return WordStart;
        }
        if (name.Contains(word, StringComparison.Ordinal))
        {
            return NameInside;
        }
        if (descriptor.Category.Contains(word, StringComparison.OrdinalIgnoreCase))
        {
            return CategoryHit;
        }
        if (descriptor.TypeId.Contains(word, StringComparison.OrdinalIgnoreCase))
        {
            return TypeIdHit;
        }
        // Short words are everywhere in prose ("in", "an"): only longer ones are looked for in the description.
        if (word.Length >= 3 && descriptor.Description?.Contains(word, StringComparison.OrdinalIgnoreCase) == true)
        {
            return DescriptionHit;
        }
        return 0;
    }

    /// <summary>
    /// True when the word is a run of consecutive initials: "cc" in "connected components", "nlm" in
    /// "denoise non local means" (the run may start at any word).
    /// </summary>
    private static bool InitialsContain(string[] nameWords, string word)
    {
        string initials = string.Concat(nameWords.Select(w => w[0]));
        return initials.Contains(word, StringComparison.Ordinal);
    }
}
