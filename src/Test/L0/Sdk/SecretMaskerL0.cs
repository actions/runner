using System.Linq;
using GitHub.DistributedTask.Logging;
using Xunit;

namespace GitHub.Runner.Common.Tests
{
    public sealed class SecretMaskerL0
    {
        // 0 keeps the per-secret search; 20 goes over the threshold of the single-pass search.
        private static SecretMasker CreateMasker(int fillerCount)
        {
            var masker = new SecretMasker();
            foreach (var i in Enumerable.Range(0, fillerCount))
            {
                masker.AddValue($"filler-secret-{i}");
            }

            return masker;
        }

        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void MasksEveryOccurrence(int fillerCount)
        {
            using var masker = CreateMasker(fillerCount);
            masker.AddValue("hunter2");

            Assert.Equal("*** a *** b ***", masker.MaskSecrets("hunter2 a hunter2 b hunter2"));
            Assert.Equal("nothing to hide", masker.MaskSecrets("nothing to hide"));
            Assert.Equal("hunter", masker.MaskSecrets("hunter"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void MasksSingleCharacterSecret(int fillerCount)
        {
            using var masker = CreateMasker(fillerCount);
            masker.AddValue("x");

            Assert.Equal("***a***", masker.MaskSecrets("xax"));
            Assert.Equal("***", masker.MaskSecrets("x"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void MasksOverlappingSecretsSharingAPrefix(int fillerCount)
        {
            using var masker = CreateMasker(fillerCount);
            masker.AddValue("abcd");
            masker.AddValue("abcdef");
            masker.AddValue("efgh");

            Assert.Equal("1 *** 2", masker.MaskSecrets("1 abcdefgh 2"));
            Assert.Equal("1 *** 2", masker.MaskSecrets("1 abcd 2"));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(20)]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void MasksSecretAndEncoderAddedAfterFirstUse(int fillerCount)
        {
            using var masker = CreateMasker(fillerCount);
            Assert.Equal("late-value", masker.MaskSecrets("late-value"));

            masker.AddValue("late-value");
            Assert.Equal("***", masker.MaskSecrets("late-value"));
            Assert.Equal("LATE-VALUE", masker.MaskSecrets("LATE-VALUE"));

            masker.AddValueEncoder(x => x.ToUpperInvariant());
            Assert.Equal("***", masker.MaskSecrets("LATE-VALUE"));
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void MasksWhenCrossingTheThreshold()
        {
            using var masker = new SecretMasker();
            foreach (var i in Enumerable.Range(10, 20))
            {
                masker.AddValue($"secret-{i}");

                // Every secret registered so far stays masked.
                foreach (var j in Enumerable.Range(10, i - 9))
                {
                    Assert.Equal("<***>", masker.MaskSecrets($"<secret-{j}>"));
                }
            }
        }
    }
}
