namespace Sy11a.Git.Rules;

// The braces of a VS Code glob (case 0010 R-070): `{a,b}` stands for each
// of its alternatives, and an alternative may hold braces of its own. A `{`
// without its `}`, or one a `\` escapes, is a literal character.
//
// The expansion has a cap: a glob that expands to more forms than the cap,
// or holds more brace groups than it, expands to none, so a hostile glob
// can neither run long nor nest deep enough to exhaust the stack.
internal static class BraceExpansion
{
    // Adds the forms of the glob to the list; false when they are more
    // than the cap.
    public static bool Expand(string glob, List<string> forms, int cap)
    {
        ArgumentNullException.ThrowIfNull(glob);
        ArgumentNullException.ThrowIfNull(forms);

        return glob.AsSpan().Count('{') <= cap && ExpandGroups(glob, forms, cap);
    }

    private static bool ExpandGroups(string glob, List<string> forms, int cap)
    {
        BraceGroup? group = FirstGroup(glob);
        if (group is null)
        {
            forms.Add(glob);
            return forms.Count <= cap;
        }

        string prefix = glob[..group.Open];
        string suffix = glob[(group.Close + 1)..];
        foreach (string alternative in group.Alternatives)
        {
            if (!ExpandGroups(prefix + alternative + suffix, forms, cap))
            {
                return false;
            }
        }

        return true;
    }

    // The first brace group of the glob that has its `}`: where it opens,
    // where it closes and its alternatives, split at its own commas.
    private static BraceGroup? FirstGroup(string glob)
    {
        int open = NextOpen(glob, 0);
        while (open >= 0)
        {
            BraceGroup? group = GroupAt(glob, open);
            if (group is not null)
            {
                return group;
            }

            open = NextOpen(glob, open + 1);
        }

        return null;
    }

    // The group that opens at the index, or null when it has no `}`.
    private static BraceGroup? GroupAt(string glob, int open)
    {
        List<string> alternatives = [];
        int depth = 0;
        int start = open + 1;
        for (int i = open + 1; i < glob.Length; i += glob[i] == '\\' ? 2 : 1)
        {
            char c = glob[i];
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}' && depth > 0)
            {
                depth--;
            }
            else if (c is '}' or ',' && depth is 0)
            {
                alternatives.Add(glob[start..i]);
                start = i + 1;
                if (c == '}')
                {
                    return new BraceGroup(open, i, alternatives);
                }
            }
        }

        return null;
    }

    // The next `{` from the index that no `\` escapes, or -1.
    private static int NextOpen(string glob, int from)
    {
        for (int i = from; i < glob.Length; i += glob[i] == '\\' ? 2 : 1)
        {
            if (glob[i] == '{')
            {
                return i;
            }
        }

        return -1;
    }

    // One brace group of a glob.
    private sealed record BraceGroup(int Open, int Close, IReadOnlyList<string> Alternatives);
}
