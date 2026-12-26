using System.Text;

namespace GitHub.Runner.Worker
{
    /// <summary>
    /// Extracts text that every match of a pattern must contain, so lines without it can be
    /// rejected without running the regex. Returns null whenever in doubt.
    /// </summary>
    internal static class RequiredLiteral
    {
        public static string Find(string pattern)
        {
            var position = 0;
            var best = Parse(pattern, ref position, out var ok, out var alternation);
            return ok && !alternation && position == pattern.Length && best.Length >= 2 ? best : null;
        }

        // Parses one sequence, up to the end of the pattern or the closing parenthesis.
        private static string Parse(string p, ref int i, out bool ok, out bool alternation)
        {
            var best = string.Empty;
            var run = new StringBuilder();
            ok = true;
            alternation = false;

            void Flush()
            {
                if (run.Length > best.Length)
                {
                    best = run.ToString();
                }

                run.Clear();
            }

            while (i < p.Length && p[i] != ')')
            {
                var c = p[i++];
                if (c == '|')
                {
                    alternation = true;
                    Flush();
                }
                else if (c == '(')
                {
                    Flush();
                    if (i < p.Length && p[i] == '?')
                    {
                        // Only plain non-capturing groups are understood.
                        if (i + 1 >= p.Length || p[i + 1] != ':')
                        {
                            ok = false;
                            return best;
                        }

                        i += 2;
                    }

                    var inner = Parse(p, ref i, out ok, out var innerAlternation);
                    if (!ok || i >= p.Length)
                    {
                        ok = false;
                        return best;
                    }

                    i++; // ')'
                    var optional = i < p.Length && (p[i] == '?' || p[i] == '*');
                    if (!optional && !innerAlternation && inner.Length > best.Length)
                    {
                        best = inner;
                    }

                    SkipQuantifier(p, ref i);
                }
                else if (c == '[')
                {
                    Flush();
                    if (!SkipClass(p, ref i))
                    {
                        ok = false;
                        return best;
                    }

                    SkipQuantifier(p, ref i);
                }
                else if (c == '{')
                {
                    ok = false;
                    return best;
                }
                else if (c == '^' || c == '$' || c == '.')
                {
                    Flush();
                    SkipQuantifier(p, ref i);
                }
                else if (c == '?' || c == '*' || c == '+')
                {
                    ok = false;
                    return best;
                }
                else
                {
                    if (c == '\\')
                    {
                        if (i >= p.Length)
                        {
                            ok = false;
                            return best;
                        }

                        c = p[i++];
                        if ("sSdDwWbB".IndexOf(c) >= 0)
                        {
                            Flush();
                            SkipQuantifier(p, ref i);
                            continue;
                        }

                        // Back-references, \x, \u and the like are not interpreted.
                        if (char.IsLetterOrDigit(c))
                        {
                            ok = false;
                            return best;
                        }
                    }

                    if (i < p.Length && (p[i] == '?' || p[i] == '*' || p[i] == '{'))
                    {
                        Flush();
                        SkipQuantifier(p, ref i);
                    }
                    else
                    {
                        run.Append(c);
                        if (i < p.Length && p[i] == '+')
                        {
                            Flush();
                            SkipQuantifier(p, ref i);
                        }
                    }
                }
            }

            Flush();
            return best;
        }

        private static void SkipQuantifier(string p, ref int i)
        {
            if (i < p.Length && (p[i] == '?' || p[i] == '*' || p[i] == '+'))
            {
                i++;
                if (i < p.Length && p[i] == '?')
                {
                    i++;
                }
            }
        }

        private static bool SkipClass(string p, ref int i)
        {
            if (i < p.Length && p[i] == '^')
            {
                i++;
            }

            if (i < p.Length && p[i] == ']')
            {
                return false;
            }

            while (i < p.Length)
            {
                var c = p[i++];
                if (c == ']')
                {
                    return true;
                }

                if (c == '[')
                {
                    return false;
                }

                if (c == '\\')
                {
                    i++;
                }
            }

            return false;
        }
    }
}
