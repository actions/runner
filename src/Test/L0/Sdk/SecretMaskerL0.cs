using GitHub.DistributedTask.Logging;
using Xunit;

namespace GitHub.Runner.Common.Tests.Sdk
{
    public sealed class SecretMaskerL0
    {
        [Theory]
        [InlineData(new[] { "abc" }, "no match here", "no match here")]
        [InlineData(new[] { "abc" }, "ab", "ab")]
        [InlineData(new[] { "abc" }, "abc", "***")]
        [InlineData(new[] { "abc" }, "ABC", "ABC")]
        [InlineData(new[] { "\u00e9" }, "e\u0301", "e\u0301")]
        // Repeated
        [InlineData(new[] { "abc" }, "abc x abc y abc", "*** x *** y ***")]
        [InlineData(new[] { "aa" }, "baaab", "b***b")]
        // Overlapping, nested and adjacent secrets merge into one mask
        [InlineData(new[] { "abcd", "cdef" }, "1abcdef2", "1***2")]
        [InlineData(new[] { "abc", "abcdef" }, "1abcdef2", "1***2")]
        [InlineData(new[] { "abc", "def" }, "1abcdef2", "1***2")]
        // Only one of many secrets is present
        [InlineData(new[] { "abc", "def", "ghi" }, "1def2", "1***2")]
        // Encoded
        [InlineData(new[] { "a b&c" }, "raw=a b&c uri=a%20b%26c", "raw=*** uri=***")]
        [InlineData(new[] { "Password123!" }, "UGFzc3dvcmQxMjMh", "***")]
        [Trait("Level", "L0")]
        [Trait("Category", "Sdk")]
        public void MasksSecrets(string[] secrets, string input, string expected)
        {
            using var masker = new SecretMasker();
            masker.AddValueEncoder(ValueEncoders.UriDataEscape);
            masker.AddValueEncoder(ValueEncoders.Base64StringEscape);
            foreach (var secret in secrets)
            {
                masker.AddValue(secret);
            }

            Assert.Equal(expected, masker.MaskSecrets(input));
        }
    }
}
