using GitHub.Runner.Worker;
using GitHub.Runner.Worker.Container;
using Xunit;
using Moq;
using GitHub.Runner.Worker.Container.ContainerHooks;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using GitHub.DistributedTask.WebApi;
using GitHub.DistributedTask.Pipelines.ContextData;
using System;
using System.IO;

namespace GitHub.Runner.Common.Tests.Worker
{

    public sealed class ContainerOperationProviderL0
    {

        private TestHostContext _hc;
        private Mock<IExecutionContext> _ec;
        private Mock<IDockerCommandManager> _dockerManager;
        private Mock<IContainerHookManager> _containerHookManager;
        private ContainerOperationProvider containerOperationProvider;
        private Mock<IJobServerQueue> serverQueue;
        private Mock<IPagingLogger> pagingLogger;
        private List<string> healthyDockerStatus = new() { "healthy" };
        private List<string> emptyDockerStatus = new() { string.Empty };
        private List<string> unhealthyDockerStatus = new() { "unhealthy" };
        private List<string> dockerLogs = new() { "log1", "log2", "log3" };

        List<ContainerInfo> containers = new();

#if OS_WINDOWS
        private const string ContainerExternalsPath = "C:\\__e";
#else
        private const string ContainerExternalsPath = "/__e";
#endif

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void MountWellKnownDirectories_UsesDefaultExternalsPathWhenEnvironmentVariableIsUnset()
        {
            var container = CreateContainerWithMounts(null);
            var externalsPath = _hc.GetDirectory(WellKnownDirectory.Externals);

            AssertMount(container, externalsPath, ContainerExternalsPath);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void MountWellKnownDirectories_UsesConfiguredExternalsPathAndKeepsOtherMounts()
        {
            var externalsPath = Path.Combine(Path.GetTempPath(), "alternate-externals");
            var container = CreateContainerWithMounts(externalsPath);

            AssertMount(container, externalsPath, ContainerExternalsPath);
            AssertMount(container, _hc.GetDirectory(WellKnownDirectory.Work), container.TranslateToContainerPath(_hc.GetDirectory(WellKnownDirectory.Work)));
            AssertMount(container, _hc.GetDirectory(WellKnownDirectory.Tools), container.TranslateToContainerPath(_hc.GetDirectory(WellKnownDirectory.Tools)));
            AssertMount(container, _hc.GetDirectory(WellKnownDirectory.Temp), container.TranslateToContainerPath(_hc.GetDirectory(WellKnownDirectory.Temp)));
            AssertMount(container, _hc.GetDirectory(WellKnownDirectory.Actions), container.TranslateToContainerPath(_hc.GetDirectory(WellKnownDirectory.Actions)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("relative/externals")]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void MountWellKnownDirectories_RejectsInvalidConfiguredExternalsPath(string externalsPath)
        {
            var exception = Assert.Throws<ArgumentException>(() => CreateContainerWithMounts(externalsPath));

            Assert.Contains("RUNNER_EXTERNALS_HOST_PATH", exception.Message);
        }

        private ContainerInfo CreateContainerWithMounts(string externalsHostPath, [CallerMemberName] string testName = "")
        {
            var originalExternalsHostPath = Environment.GetEnvironmentVariable("RUNNER_EXTERNALS_HOST_PATH");
            var originalContainerHooksPath = Environment.GetEnvironmentVariable(Constants.Hooks.ContainerHooksPath);
            try
            {
                Environment.SetEnvironmentVariable("RUNNER_EXTERNALS_HOST_PATH", externalsHostPath);
                Setup(testName);

                var githubContext = new GitHubContext
                {
                    ["workspace"] = new StringContextData(_hc.GetDirectory(WellKnownDirectory.Work))
                };
                var expressionValues = new DictionaryContextData
                {
                    ["github"] = githubContext
                };
                _ec.Setup(x => x.ExpressionValues).Returns(expressionValues);

                var container = new ContainerInfo(_hc, new GitHub.DistributedTask.Pipelines.JobContainer { Image = "ubuntu:16.04" });
                containerOperationProvider.MountWellKnownDirectories(_ec.Object, container);
                return container;
            }
            finally
            {
                Environment.SetEnvironmentVariable("RUNNER_EXTERNALS_HOST_PATH", originalExternalsHostPath);
                Environment.SetEnvironmentVariable(Constants.Hooks.ContainerHooksPath, originalContainerHooksPath);
            }
        }

        private void AssertMount(ContainerInfo container, string sourcePath, string targetPath)
        {
            Assert.Contains(container.MountVolumes, mount => mount.SourceVolumePath == sourcePath && mount.TargetVolumePath == targetPath);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async void RunServiceContainersHealthcheck_UnhealthyServiceContainer_AssertFailedTask()
        {
            //Arrange
            Setup();
            _dockerManager.Setup(x => x.DockerInspect(_ec.Object, It.IsAny<string>(), It.IsAny<string>())).Returns(Task.FromResult(unhealthyDockerStatus));

            //Act
            try
            {
                await containerOperationProvider.RunContainersHealthcheck(_ec.Object, containers);
            }
            catch (InvalidOperationException)
            {

                //Assert
                Assert.Equal(TaskResult.Failed, _ec.Object.Result ?? TaskResult.Failed);
            }
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async void RunServiceContainersHealthcheck_UnhealthyServiceContainer_AssertExceptionThrown()
        {
            //Arrange
            Setup();
            _dockerManager.Setup(x => x.DockerInspect(_ec.Object, It.IsAny<string>(), It.IsAny<string>())).Returns(Task.FromResult(unhealthyDockerStatus));

            //Act and Assert
            await Assert.ThrowsAsync<InvalidOperationException>(() => containerOperationProvider.RunContainersHealthcheck(_ec.Object, containers));

        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async void RunServiceContainersHealthcheck_healthyServiceContainer_AssertSucceededTask()
        {
            //Arrange
            Setup();
            _dockerManager.Setup(x => x.DockerInspect(_ec.Object, It.IsAny<string>(), It.IsAny<string>())).Returns(Task.FromResult(healthyDockerStatus));

            //Act
            await containerOperationProvider.RunContainersHealthcheck(_ec.Object, containers);

            //Assert
            Assert.Equal(TaskResult.Succeeded, _ec.Object.Result ?? TaskResult.Succeeded);

        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public async void RunServiceContainersHealthcheck_healthyServiceContainerWithoutHealthcheck_AssertSucceededTask()
        {
            //Arrange
            Setup();
            _dockerManager.Setup(x => x.DockerInspect(_ec.Object, It.IsAny<string>(), It.IsAny<string>())).Returns(Task.FromResult(emptyDockerStatus));

            //Act
            await containerOperationProvider.RunContainersHealthcheck(_ec.Object, containers);

            //Assert
            Assert.Equal(TaskResult.Succeeded, _ec.Object.Result ?? TaskResult.Succeeded);

        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void InitializeWithCorrectManager()
        {
            containers.Add(new ContainerInfo() { ContainerImage = "ubuntu:16.04" });
            _hc = new TestHostContext(this, "Test");
            _ec = new Mock<IExecutionContext>();
            serverQueue = new Mock<IJobServerQueue>();
            pagingLogger = new Mock<IPagingLogger>();

            containerOperationProvider = new ContainerOperationProvider();

            _hc.SetSingleton<IJobServerQueue>(serverQueue.Object);
            _hc.SetSingleton<IPagingLogger>(pagingLogger.Object);


            _ec.Setup(x => x.Global).Returns(new GlobalContext());

            Environment.SetEnvironmentVariable(Constants.Hooks.ContainerHooksPath, "/tmp/k8s/index.js");
            _dockerManager = new Mock<IDockerCommandManager>();
            _dockerManager.Setup(x => x.Initialize(_hc)).Throws(new Exception("Docker manager's Initialize should not be called"));

            _containerHookManager = new Mock<IContainerHookManager>();
            _hc.SetSingleton<IDockerCommandManager>(_dockerManager.Object);
            _hc.SetSingleton<IContainerHookManager>(_containerHookManager.Object);

            containerOperationProvider.Initialize(_hc);

            Environment.SetEnvironmentVariable(Constants.Hooks.ContainerHooksPath, null);
            _containerHookManager = new Mock<IContainerHookManager>();
            _containerHookManager.Setup(x => x.Initialize(_hc)).Throws(new Exception("Container hook manager's Initialize should not be called"));

            _dockerManager = new Mock<IDockerCommandManager>();
            _hc.SetSingleton<IDockerCommandManager>(_dockerManager.Object);
            _hc.SetSingleton<IContainerHookManager>(_containerHookManager.Object);

            containerOperationProvider.Initialize(_hc);
        }

        private void Setup([CallerMemberName] string testName = "")
        {
            // Ensure no leaked container hooks path from other tests so the docker manager is initialized.
            Environment.SetEnvironmentVariable(Constants.Hooks.ContainerHooksPath, null);
            containers.Add(new ContainerInfo() { ContainerImage = "ubuntu:16.04" });
            _hc = new TestHostContext(this, testName);
            _ec = new Mock<IExecutionContext>();
            serverQueue = new Mock<IJobServerQueue>();
            pagingLogger = new Mock<IPagingLogger>();

            _dockerManager = new Mock<IDockerCommandManager>();
            _containerHookManager = new Mock<IContainerHookManager>();
            containerOperationProvider = new ContainerOperationProvider();

            _hc.SetSingleton<IJobServerQueue>(serverQueue.Object);
            _hc.SetSingleton<IPagingLogger>(pagingLogger.Object);

            _hc.SetSingleton<IDockerCommandManager>(_dockerManager.Object);
            _hc.SetSingleton<IContainerHookManager>(_containerHookManager.Object);

            _ec.Setup(x => x.Global).Returns(new GlobalContext());

            containerOperationProvider.Initialize(_hc);
        }
    }
}
