using GitHub.Services.Common;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace GitHub.DistributedTask.Logging
{
    internal sealed class RegexSecret : ISecret
    {
        private static readonly TimeSpan s_defaultMatchTimeout = TimeSpan.FromSeconds(1);

        public RegexSecret(String pattern)
            : this(pattern, s_defaultMatchTimeout)
        {
        }

        internal RegexSecret(String pattern, TimeSpan matchTimeout)
        {
            ArgumentUtility.CheckStringForNullOrEmpty(pattern, nameof(pattern));
            m_pattern = pattern;
            m_regex = CreateRegex(pattern, matchTimeout);
        }

        private static Regex CreateRegex(String pattern, TimeSpan matchTimeout)
        {
            try
            {
                return new Regex(pattern, RegexOptions.NonBacktracking, matchTimeout);
            }
            catch (NotSupportedException)
            {
                // Fall back to the backtracking engine for patterns using constructs
                // unsupported by NonBacktracking (such as lookarounds or backreferences),
                // bounded by matchTimeout so pathological inputs cannot stall the runner.
                return new Regex(pattern, RegexOptions.None, matchTimeout);
            }
        }

        public override Boolean Equals(Object obj)
        {
            var item = obj as RegexSecret;
            if (item == null)
            {
                return false;
            }
            return String.Equals(m_pattern, item.m_pattern, StringComparison.Ordinal);
        }

        public override int GetHashCode() => m_pattern.GetHashCode();

        public IEnumerable<ReplacementPosition> GetPositions(String input)
        {
            if (String.IsNullOrEmpty(input))
            {
                yield break;
            }

            Int32 startIndex = 0;
            while (startIndex < input.Length)
            {
                Match match = null;
                Boolean timedOut = false;
                try
                {
                    match = m_regex.Match(input, startIndex);
                }
                catch (RegexMatchTimeoutException)
                {
                    timedOut = true;
                }

                if (timedOut)
                {
                    // Fail closed so a match timeout can never leak an unmasked secret.
                    yield return new ReplacementPosition(0, input.Length);
                    yield break;
                }

                if (match.Success)
                {
                    startIndex = match.Index + Math.Max(1, match.Length);
                    yield return new ReplacementPosition(match.Index, match.Length);
                }
                else
                {
                    yield break;
                }
            }
        }

        private readonly String m_pattern;
        private readonly Regex m_regex;
    }
}
