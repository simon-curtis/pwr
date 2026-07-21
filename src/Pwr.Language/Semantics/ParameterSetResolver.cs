namespace Pwr.Language.Semantics;

internal enum ParameterSetResolution
{
    NotApplicable,
    Selected,
    Ambiguous,
    NoMatch,
}

internal static class ParameterSetResolver
{
    public static ParameterSetResolution Resolve(
        IReadOnlyList<string> setNames,
        IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> parameterSets,
        IReadOnlyList<bool> mandatoryParameters,
        ReadOnlySpan<bool> supplied,
        string? defaultParameterSetName,
        out string? selectedSetName)
        => Resolve(
            setNames,
            parameterSets,
            mandatoryParameters,
            supplied,
            defaultParameterSetName,
            initialCandidates: default,
            out selectedSetName);

    public static ParameterSetResolution Resolve(
        IReadOnlyList<string> setNames,
        IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> parameterSets,
        IReadOnlyList<bool> mandatoryParameters,
        ReadOnlySpan<bool> supplied,
        string? defaultParameterSetName,
        ReadOnlySpan<bool> initialCandidates,
        out string? selectedSetName)
    {
        selectedSetName = null;
        if (setNames.Count == 0) return ParameterSetResolution.NotApplicable;

        Span<bool> candidates = setNames.Count <= 128
            ? stackalloc bool[setNames.Count]
            : new bool[setNames.Count];
        if (initialCandidates.Length == setNames.Count)
        {
            initialCandidates.CopyTo(candidates);
        }
        else
        {
            candidates.Fill(true);
        }
        for (var parameterIndex = 0; parameterIndex < parameterSets.Count; parameterIndex++)
        {
            if (parameterIndex >= supplied.Length || !supplied[parameterIndex] ||
                parameterSets[parameterIndex].Count == 0)
            {
                continue;
            }

            for (var setIndex = 0; setIndex < setNames.Count; setIndex++)
            {
                if (!candidates[setIndex]) continue;
                candidates[setIndex] = ContainsSet(parameterSets[parameterIndex], setNames[setIndex]);
            }
        }

        var candidateCount = Count(candidates);
        if (candidateCount == 0) return ParameterSetResolution.NoMatch;
        if (candidateCount == 1)
        {
            selectedSetName = setNames[IndexOf(candidates, value: true)];
            return ParameterSetResolution.Selected;
        }

        var defaultIndex = FindSet(setNames, defaultParameterSetName);
        if (defaultIndex >= 0 && candidates[defaultIndex])
        {
            selectedSetName = setNames[defaultIndex];
            return ParameterSetResolution.Selected;
        }

        Span<bool> satisfied = setNames.Count <= 128
            ? stackalloc bool[setNames.Count]
            : new bool[setNames.Count];
        for (var setIndex = 0; setIndex < setNames.Count; setIndex++)
        {
            if (!candidates[setIndex]) continue;
            satisfied[setIndex] = HasAllMandatoryParameters(
                setNames[setIndex], parameterSets, mandatoryParameters, supplied);
        }

        var satisfiedCount = Count(satisfied);
        if (satisfiedCount == 1)
        {
            selectedSetName = setNames[IndexOf(satisfied, value: true)];
            return ParameterSetResolution.Selected;
        }

        return ParameterSetResolution.Ambiguous;
    }

    public static bool IsMandatory(
        int parameterIndex,
        string? selectedSetName,
        IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> parameterSets,
        IReadOnlyList<bool> mandatoryParameters)
    {
        if (parameterIndex < mandatoryParameters.Count && mandatoryParameters[parameterIndex]) return true;
        if (selectedSetName is null || parameterIndex >= parameterSets.Count) return false;
        foreach (var parameterSet in parameterSets[parameterIndex])
        {
            if (parameterSet.IsMandatory &&
                parameterSet.Name.Equals(selectedSetName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    public static string[] GetSetNames(
        IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> parameterSets,
        string? defaultParameterSetName = null)
    {
        var names = parameterSets.SelectMany(sets => sets)
            .Select(set => set.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (defaultParameterSetName is null ||
            names.Contains(defaultParameterSetName, StringComparer.OrdinalIgnoreCase))
        {
            return names;
        }
        return [.. names, defaultParameterSetName];
    }

    private static bool HasAllMandatoryParameters(
        string setName,
        IReadOnlyList<IReadOnlyList<ParameterSetMetadata>> parameterSets,
        IReadOnlyList<bool> mandatoryParameters,
        ReadOnlySpan<bool> supplied)
    {
        var count = Math.Max(parameterSets.Count, mandatoryParameters.Count);
        for (var parameterIndex = 0; parameterIndex < count; parameterIndex++)
        {
            if (!IsMandatory(parameterIndex, setName, parameterSets, mandatoryParameters)) continue;
            if (parameterIndex >= supplied.Length || !supplied[parameterIndex]) return false;
        }
        return true;
    }

    private static int FindSet(IReadOnlyList<string> setNames, string? name)
    {
        if (name is null) return -1;
        for (var index = 0; index < setNames.Count; index++)
        {
            if (setNames[index].Equals(name, StringComparison.OrdinalIgnoreCase)) return index;
        }
        return -1;
    }

    private static bool ContainsSet(IReadOnlyList<ParameterSetMetadata> parameterSets, string name)
    {
        foreach (var parameterSet in parameterSets)
        {
            if (parameterSet.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static int Count(ReadOnlySpan<bool> values)
    {
        var count = 0;
        foreach (var value in values)
        {
            if (value) count++;
        }
        return count;
    }

    private static int IndexOf(ReadOnlySpan<bool> values, bool value)
    {
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] == value) return index;
        }
        return -1;
    }
}
