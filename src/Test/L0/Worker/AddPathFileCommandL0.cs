using System.Collections.Generic;
using System.IO;
using GitHub.Runner.Worker;
using Moq;
using Xunit;

namespace GitHub.Runner.Common.Tests.Worker
{
    public sealed class AddPathFileCommandL0
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        [Trait("Level", "L0")]
        [Trait("Category", "Worker")]
        public void KeepsLastOccurrenceInOrder(bool deferred)
        {
            var context = new Mock<IExecutionContext>();
            var global = new GlobalContext { PrependPath = new List<string> { "existing", "a" } };
            context.SetupGet(x => x.Global).Returns(global);
            var paths = deferred ? new List<string>(global.PrependPath) : global.PrependPath;
            if (deferred)
            {
                context.SetupGet(x => x.DeferredPrependPath).Returns(paths);
            }

            var file = Path.GetTempFileName();
            try
            {
                var command = new AddPathFileCommand();
                File.WriteAllLines(file, new[] { "b", "a", "", "c", "b", "c" });
                command.ProcessCommand(context.Object, file, null);
                Assert.Equal(new[] { "existing", "a", "b", "c" }, paths);

                File.WriteAllText(file, "b");
                command.ProcessCommand(context.Object, file, null);
                Assert.Equal(new[] { "existing", "a", "c", "b" }, paths);
                if (deferred)
                {
                    Assert.Equal(new[] { "existing", "a" }, global.PrependPath);
                }
            }
            finally
            {
                File.Delete(file);
            }
        }
    }
}
