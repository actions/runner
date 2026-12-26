using GitHub.Runner.Worker;
using Xunit;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class RequiredLiteralL0
    {
        [Theory]
        [InlineData(@"^(\d+)\s+TS(\d+)$", "TS")]
        [InlineData(@"^\s*File\s(.*)$", "File")]
        [InlineData(@"^(.+\.go):(\d+)", ".go")]
        [InlineData(@"(?:error)+: (.*)", "error")]
        [InlineData(@"abc?def", "def")]
        [InlineData(@"(error|warning): (.*)", ": ")]
        [InlineData(@"(?:error)? done", " done")]
        [InlineData(@"error|warning", null)]
        [InlineData(@"(?i)error", null)]
        [InlineData(@"(?!ok)error", null)]
        [InlineData(@"a{2}bcd", null)]
        [InlineData(@"\x41bcd", null)]
        [InlineData(@"^\s*([^\s].*)$", null)]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void FindsOnlyMandatoryText(string pattern, string expected)
        {
            Assert.Equal(expected, RequiredLiteral.Find(pattern));
        }
    }
}
