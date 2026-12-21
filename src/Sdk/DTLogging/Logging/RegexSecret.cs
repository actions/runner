using GitHub.Services.Common;
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
            m_matchTimeout = matchTimeout;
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
                // unsupported by NonBacktracking (such as lookarounds or backreferences).
                // matchTimeout bounds each individual Match call; GetPositions also enforces
                // a total per-input deadline so repeated matches cannot stall the runner.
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

            Int64 startTimestamp = m_matchTimeout != Regex.InfiniteMatchTimeout
                ? Stopwatch.GetTimestamp()
                : 0;
            Int32 startIndex = 0;
            while (startIndex < input.Length)
            {
                if (startIndex > 0 &&
                    startTimestamp != 0 &&
                    Stopwatch.GetElapsedTime(startTimestamp) >= m_matchTimeout)
                {
                    // Fail closed so a per-input deadline expiry can never leak an unmasked secret.
                    yield return new ReplacementPosition(0, input.Length);
                    yield break;
                }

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
                    yield return new ReplacementPosition(match.Index, match.Length);
                    if (match.Index + match.Length >= input.Length)
                    {
                        // This match already covers through the end of input; any later match
                        // starting at match.Index + 1 would be absorbed during range merging.
                        yield break;
                    }

                    startIndex = match.Index + 1;
                }
                else
                {
                    yield break;
                }
            }
        }

        private readonly String m_pattern;
        private readonly TimeSpan m_matchTimeout;
        private readonly Regex m_regex;
    }
}
