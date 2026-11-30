using System;
using System.Collections.Generic;
using System.Linq;
using GitHub.DistributedTask.WebApi;
using Xunit;

namespace GitHub.Runner.Common.Tests
{
    public sealed class JobServerQueueL0
    {
        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void BatchResultUploadsGroupsIndependentLogs()
        {
            var files = Enumerable.Range(0, 5)
                .Select(i => Log(Guid.NewGuid(), $"step-{i}.log"))
                .ToList();

            var batches = JobServerQueue.BatchResultUploads(files, maxConcurrentLogs: 4);

            Assert.Equal(new[] { 4, 1 }, batches.Select(batch => batch.Count));
            Assert.Equal(files.Take(4), batches[0]);
            Assert.Equal(files.Skip(4), batches[1]);
        }

        [Fact]
        [Trait("Level", "L0")]
        [Trait("Category", "Common")]
        public void BatchResultUploadsKeepsBlocksAndAttachmentsOrdered()
        {
            var record = Guid.NewGuid();
            var files = new List<ResultsUploadFileInfo>
            {
                Log(record, "first-block.log"),
                Log(record, "second-block.log"),
                Log(Guid.NewGuid(), "second-block.log"),
                Attachment(ChecksAttachmentType.StepSummary, "summary.md"),
                Log(Guid.NewGuid(), "step.log"),
                Attachment(CoreAttachmentType.ResultsDiagnosticLog, "diagnostic.log"),
                Log(Guid.NewGuid(), "job.log"),
            };

            var batches = JobServerQueue.BatchResultUploads(files, maxConcurrentLogs: 4);

            Assert.All(batches, batch => Assert.Single(batch));
            Assert.Equal(files, batches.Select(batch => batch[0]));
        }

        private static ResultsUploadFileInfo Log(Guid recordId, string path) =>
            new()
            {
                Type = CoreAttachmentType.ResultsLog,
                RecordId = recordId,
                Path = path,
            };

        private static ResultsUploadFileInfo Attachment(string type, string path) =>
            new()
            {
                Type = type,
                Path = path,
            };
    }
}
