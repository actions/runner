using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using GitHub.Runner.Common.Util;
using GitHub.Runner.Sdk;
using Xunit;

namespace GitHub.Runner.Common.Tests.Util
{
    public class NodeUtilL0
    {
        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        [InlineData(null)]
        [InlineData("node24")]
        [InlineData("node20")]
        [InlineData("node16")]
        [InlineData("invalid")]
        public void InternalNodeVersionIsAlwaysNode24(string forcedVersion)
        {
            const string variable = "ACTIONS_RUNNER_FORCED_INTERNAL_NODE_VERSION";
            var originalValue = Environment.GetEnvironmentVariable(variable);
            try
            {
                Environment.SetEnvironmentVariable(variable, forcedVersion);

                Assert.Equal("node24", NodeUtil.GetInternalNodeVersion());
            }
            finally
            {
                Environment.SetEnvironmentVariable(variable, originalValue);
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void BothNodeMajorVersionsAreBundled()
        {
            Assert.Equal(new[] { "node24", "node26" }, NodeUtil.BuiltInNodeVersions);
        }

        [Theory]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        [InlineData("node24", "24")]
        [InlineData("node26", "26")]
        public async Task BundledRuntimeReportsExpectedMajorVersion(string runtime, string expectedMajor)
        {
            var node = Path.Combine(TestUtil.GetSrcPath(), "..", "_layout", "externals", runtime, "bin", $"node{IOUtil.ExeExtension}");
            var startInfo = new ProcessStartInfo(node)
            {
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("-p");
            startInfo.ArgumentList.Add("process.versions.node");
            using var process = Process.Start(startInfo);
            var nodeVersion = (await process.StandardOutput.ReadToEndAsync()).Trim();
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
            Assert.StartsWith($"{expectedMajor}.", nodeVersion);
        }
    }
}
