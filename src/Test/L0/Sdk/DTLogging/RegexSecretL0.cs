using System;
using System.Diagnostics;
using System.Linq;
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
        public void MasksLongLinesInLinearTime()
        {
            using var masker = new SecretMasker();
            masker.AddRegex(UrlCredentialsPattern);

            var longLine = new string('x', 100_000);
            var longLineWithMatch = longLine + "://user:pass@example.org";

            var stopwatch = Stopwatch.StartNew();
            Assert.Equal(longLine, masker.MaskSecrets(longLine));
            Assert.Equal("***example.org", masker.MaskSecrets(longLineWithMatch));
            stopwatch.Stop();

            Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5),
                $"Expected linear-time masking, took {stopwatch.Elapsed.TotalMilliseconds:F1} ms");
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
            // Lookahead forces fallback to the backtracking engine; (a+)+b triggers catastrophic backtracking.
            var secret = new RegexSecret(@"(?=(a+)+b)", TimeSpan.FromMilliseconds(10));
            var input = new string('a', 40) + "c";

            var positions = secret.GetPositions(input).ToList();

            var position = Assert.Single(positions);
            Assert.Equal(0, position.Start);
            Assert.Equal(input.Length, position.Length);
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
        public void ZeroLengthMatchTerminates()
        {
            var secret = new RegexSecret("a*");
            var positions = secret.GetPositions("bbb").ToList();

            Assert.Equal(3, positions.Count);
        }
    }
}
