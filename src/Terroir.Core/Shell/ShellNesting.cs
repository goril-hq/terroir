namespace Terroir.Core.Shell;

/// <summary>
/// A linear count of how deep a command nests, made before anything parses it (audit CTRL-02): the
/// readers recurse once per level, and a stack overflow cannot be caught. It counts opening
/// <c>(</c> and <c>{</c> (so <c>$(</c>, <c>@(</c>, <c>&lt;(</c> and <c>${</c> too) minus closing ones,
/// never below zero. Quotes are not tracked: counting inside a string only refuses more (fail closed).
/// </summary>
public static class ShellNesting
{
    public static bool Exceeds(string text, int limit = ShellParser.MaxNesting)
    {
        var depth = 0;
        foreach (var c in text)
        {
            switch (c)
            {
                case '(' or '{':
                    if (++depth > limit)
                    {
                        return true;
                    }

                    break;
                case ')' or '}':
                    if (depth > 0)
                    {
                        depth--;
                    }

                    break;
            }
        }

        return false;
    }
}
