using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using GitHub.DistributedTask.Logging;
using Xunit;

namespace GitHub.Runner.Common.Tests.Sdk.DTLogging
{
    public sealed class RegexSecretL0
    {
        private const string UrlCredentialsPattern =
            @"(?:[a-zA-Z][a-zA-Z\d+-.]*):\/\/([a-zA-Z\d\-._~\!$&'()*+,;=%]+):([a-zA-Z\d\-._~\!$&'()*+,;=:%]*)@";

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void MasksMultipleUrlCredentialsOnSameLine()
        {
            using var masker = new SecretMasker();
            masker.AddRegex(UrlCredentialsPattern);

            var masked = masker.MaskSecrets("first https://u1:p1@a.example second http://u2:p2@b.example");

            Assert.Equal("first ***a.example second ***b.example", masked);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void PreservesOverlappingRegexMatches()
        {
            using var masker = new SecretMasker();
            masker.AddRegex("ab|bcdef");
            masker.AddRegex(@"key=\w{4}|=\w+");

            Assert.Equal("***", masker.MaskSecrets("abcdef"));
            Assert.Equal("***", masker.MaskSecrets("key=abcdefgh"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void MasksLongLinesWithoutQuadraticBacktracking()
        {
            using var masker = new SecretMasker();
            masker.AddRegex(UrlCredentialsPattern);

            var longLine = new string('x', 100_000);
            var longLineWithUrl = longLine + " https://user:pass@example.org";

            var stopwatch = Stopwatch.StartNew();
            Assert.Equal(longLine, masker.MaskSecrets(longLine));
            Assert.Equal(longLine + " ***example.org", masker.MaskSecrets(longLineWithUrl));
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"Expected fast masking on 100k-char lines, took {stopwatch.Elapsed.TotalMilliseconds:F1} ms");
        }

        [Theory]
        [InlineData("^abc", "abc abc")]
        [InlineData("abc$", "abc abc")]
        [InlineData(@"\bsecret\b", "mysecret secret secret2")]
        [InlineData("a.*?b", "axb ayb")]
        [InlineData("ab|abc", "abc ab")]
        [InlineData("(?m)^key=\\w+", "key=one\nfoo key=two\nkey=three")]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void MatchesBacktrackingEngineSemantics(string pattern, string input)
        {
            var backtracking = new Regex(pattern, RegexOptions.None);
            var expected = new List<(int Start, int Length)>();
            int startIndex = 0;
            while (startIndex < input.Length)
            {
                var match = backtracking.Match(input, startIndex);
                if (!match.Success)
                {
                    break;
                }

                expected.Add((match.Index, match.Length));
                if (match.Index + match.Length >= input.Length)
                {
                    break;
                }

                startIndex = match.Index + 1;
            }

            var secret = new RegexSecret(pattern);
            var actual = secret.GetPositions(input).Select(p => (p.Start, p.Length)).ToList();

            Assert.Equal(expected, actual);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void FallsBackToBacktrackingEngineForUnsupportedConstructs()
        {
            using var masker = new SecretMasker();
            // Lookbehind and backreference are not supported by RegexOptions.NonBacktracking.
            masker.AddRegex(@"(?<=token=)[a-zA-Z0-9]+");
            masker.AddRegex(@"([a-z]{3})-\1");

            Assert.Equal("token=*** ok", masker.MaskSecrets("token=secret123 ok"));
            Assert.Equal("pair *** end", masker.MaskSecrets("pair abc-abc end"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void FailsClosedWhenBacktrackingRegexTimesOut()
        {
            // Backreference forces fallback to the backtracking engine; nested quantifier
            // triggers catastrophic backtracking and RegexMatchTimeoutException.
            var secret = new RegexSecret(@"^(\w+\s?)*\1$", TimeSpan.FromMilliseconds(10));
            var input = new string('a', 40) + "!";

            var positions = secret.GetPositions(input).ToList();

            var position = Assert.Single(positions);
            Assert.Equal(0, position.Start);
            Assert.Equal(input.Length, position.Length);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void FailsClosedWhenPerInputDeadlineExpires()
        {
            // A 1-tick deadline ensures repeated matches on a long input hit the
            // per-input Stopwatch deadline and fail closed by masking the full line.
            var secret = new RegexSecret("a+", TimeSpan.FromTicks(1));
            var input = new string('a', 10_000) + "b";

            var positions = secret.GetPositions(input).ToList();

            Assert.Contains(positions, p => p.Start == 0 && p.Length == input.Length);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void InvalidPatternStillThrowsArgumentException()
        {
            Assert.ThrowsAny<ArgumentException>(() => new RegexSecret("[unclosed"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void ZeroLengthMatchTerminatesAtExpectedPositions()
        {
            var secret = new RegexSecret("a*");
            var positions = secret.GetPositions("bbb").Select(p => (p.Start, p.Length)).ToList();

            Assert.Equal(new[] { (0, 0), (1, 0), (2, 0) }, positions);
        }
    }
}
