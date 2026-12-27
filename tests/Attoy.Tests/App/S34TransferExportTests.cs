using System.Text;
using System.Text.Json;
using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34TransferExportTests
{
    private string _dir = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-transfer-export-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public async Task History_exporter_writes_csv_bom_escaped_fields_and_pretty_json()
    {
        var entries = new List<TransferHistoryEntry>
        {
            new()
            {
                Id = "transfer_a",
                Timestamp = new DateTimeOffset(2026, 12, 27, 1, 2, 3, TimeSpan.Zero),
                Direction = TransferDirection.Upload,
                Name = "report, \"final\".csv",
                SourcePath = "/local/a,b",
                TargetPath = "/remote/c\"d",
                TotalBytes = 2048,
                State = TransferState.Failed,
                ErrorMessage = "disk, \"full\"\nline2",
            },
            new()
            {
                Id = "transfer_b",
                Timestamp = new DateTimeOffset(2026, 12, 27, 2, 3, 4, TimeSpan.Zero),
                Direction = TransferDirection.Download,
                Name = "folder",
                SourcePath = "/remote/folder",
                TargetPath = "/local/folder",
                TotalBytes = 10,
                State = TransferState.Completed,
                IsFolder = true,
                FileCount = 3,
                CompletedFiles = 3,
            },
        };

        var csvPath = Path.Combine(_dir, "history.csv");
        await TransferHistoryExporter.WriteAsync(csvPath, entries);
        var csvBytes = await File.ReadAllBytesAsync(csvPath);
        Assert.IsGreaterThan(3, csvBytes.Length);
        Assert.AreEqual(0xEF, csvBytes[0]);
        Assert.AreEqual(0xBB, csvBytes[1]);
        Assert.AreEqual(0xBF, csvBytes[2]);
        var csv = Encoding.UTF8.GetString(csvBytes, 3, csvBytes.Length - 3);
        StringAssert.StartsWith(csv,
            "时间,方向,名称,状态,源路径,目标路径,大小(字节),是否文件夹,文件数,已完成文件数,错误信息,记录ID\r\n");
        StringAssert.Contains(csv, "\"report, \"\"final\"\".csv\"");
        StringAssert.Contains(csv, "\"/remote/c\"\"d\""); // fields with quotes are wrapped and quotes doubled
        StringAssert.Contains(csv, "\"disk, \"\"full\"\"\nline2\"");
        StringAssert.Contains(csv, "上传,\"report");
        StringAssert.Contains(csv, "下载,folder");
        StringAssert.Contains(csv, ",2048,否,0,0,");
        StringAssert.Contains(csv, ",10,是,3,3,");
        StringAssert.Contains(csv, ",transfer_a\r\n");

        var jsonPath = Path.Combine(_dir, "history.json");
        await TransferHistoryExporter.WriteAsync(jsonPath, entries);
        var jsonBytes = await File.ReadAllBytesAsync(jsonPath);
        Assert.AreEqual((byte)'[', jsonBytes[0]);
        var json = await File.ReadAllTextAsync(jsonPath);
        StringAssert.Contains(json, "\n  {");
        using var document = JsonDocument.Parse(json);
        Assert.AreEqual(2, document.RootElement.GetArrayLength());
        var first = document.RootElement[0];
        Assert.AreEqual("transfer_a", first.GetProperty("id").GetString());
        Assert.AreEqual("upload", first.GetProperty("direction").GetString());
        Assert.AreEqual("failed", first.GetProperty("state").GetString());
        Assert.AreEqual("report, \"final\".csv", first.GetProperty("name").GetString());
        Assert.AreEqual("/remote/c\"d", first.GetProperty("targetPath").GetString());
        Assert.AreEqual("disk, \"full\"\nline2", first.GetProperty("errorMessage").GetString());
        Assert.AreEqual(2048, first.GetProperty("totalBytes").GetInt64());
        Assert.IsFalse(first.GetProperty("isFolder").GetBoolean());
        var second = document.RootElement[1];
        Assert.IsTrue(second.GetProperty("isFolder").GetBoolean());
        Assert.AreEqual(3, second.GetProperty("fileCount").GetInt32());
        Assert.AreEqual(3, second.GetProperty("completedFiles").GetInt32());
    }

    [TestMethod]
    public async Task Transfer_center_exports_current_filter_and_handles_errors()
    {
        var history = new TransferHistoryStore();
        history.Add(new TransferHistoryEntry
        {
            Name = "report.txt",
            Direction = TransferDirection.Upload,
            SourcePath = "/local/report.txt",
            TargetPath = "/remote/report.txt",
            State = TransferState.Completed,
        });
        history.Add(new TransferHistoryEntry
        {
            Name = "archive.zip",
            Direction = TransferDirection.Download,
            SourcePath = "/remote/archive.zip",
            TargetPath = "/local/archive.zip",
            State = TransferState.Failed,
            ErrorMessage = "disk full",
        });
        using var center = new TransferCenterViewModel(new TransferQueueViewModel(history));
        Assert.IsTrue(center.CanExportVisibleHistory);

        center.SelectedHistoryFilter = center.HistoryFilters.Single(option => option.Value == "failed");
        var csvPath = Path.Combine(_dir, "filtered.csv");
        Assert.IsTrue(await center.ExportVisibleHistoryAsync(csvPath));
        StringAssert.Contains(center.StatusMessage, "已导出 1 条历史记录");
        var csv = await File.ReadAllTextAsync(csvPath);
        StringAssert.Contains(csv, "archive.zip");
        Assert.DoesNotContain("report.txt", csv);

        center.SelectedHistoryFilter = center.HistoryFilters.Single(option => option.Value == "completed");
        var jsonPath = Path.Combine(_dir, "filtered.json");
        Assert.IsTrue(await center.ExportVisibleHistoryAsync(jsonPath));
        using (var document = JsonDocument.Parse(await File.ReadAllTextAsync(jsonPath)))
        {
            Assert.AreEqual(1, document.RootElement.GetArrayLength());
            Assert.AreEqual("report.txt", document.RootElement[0].GetProperty("name").GetString());
        }

        center.HistoryQuery = "no-such-entry";
        Assert.IsFalse(center.CanExportVisibleHistory);
        var nonePath = Path.Combine(_dir, "none.csv");
        Assert.IsFalse(await center.ExportVisibleHistoryAsync(nonePath));
        StringAssert.Contains(center.StatusMessage, "没有可导出");
        Assert.IsFalse(File.Exists(nonePath));

        center.HistoryQuery = string.Empty;
        var invalidPath = Path.Combine(_dir, "history.txt");
        Assert.IsFalse(await center.ExportVisibleHistoryAsync(invalidPath));
        StringAssert.Contains(center.StatusMessage, "仅支持导出");
        Assert.IsFalse(File.Exists(invalidPath));
    }

    [TestMethod]
    public void Transfer_center_batch_retries_visible_failed_history()
    {
        var baseTime = new DateTimeOffset(2026, 12, 27, 3, 0, 0, TimeSpan.Zero);
        var history = new TransferHistoryStore();
        history.Add(new TransferHistoryEntry
        {
            Name = "alpha.txt",
            Timestamp = baseTime,
            Direction = TransferDirection.Upload,
            SourcePath = "/local/alpha.txt",
            TargetPath = "/remote/alpha.txt",
            State = TransferState.Failed,
        });
        history.Add(new TransferHistoryEntry
        {
            Name = "beta.bin",
            Timestamp = baseTime.AddSeconds(3),
            Direction = TransferDirection.Download,
            SourcePath = "/remote/beta.bin",
            TargetPath = "/local/beta.bin",
            State = TransferState.Failed,
        });
        history.Add(new TransferHistoryEntry
        {
            Name = "gamma.txt",
            Timestamp = baseTime.AddSeconds(5),
            Direction = TransferDirection.Upload,
            SourcePath = "/local/gamma.txt",
            TargetPath = "/remote/gamma.txt",
            State = TransferState.Completed,
        });
        history.Add(new TransferHistoryEntry
        {
            Name = "delta.txt",
            Timestamp = baseTime.AddSeconds(7),
            Direction = TransferDirection.Upload,
            SourcePath = "/local/delta.txt",
            TargetPath = "/remote/delta.txt",
            State = TransferState.Cancelled,
        });
        using var center = new TransferCenterViewModel(new TransferQueueViewModel(history));
        var retried = new List<TransferHistoryEntry>();
        center.RetryHistoryRequested += entry => retried.Add(entry);
        Assert.AreEqual(2, center.VisibleFailedHistoryCount);
        Assert.IsTrue(center.HasVisibleFailedHistory);

        center.RetryFailedHistoryCommand.Execute(null);
        Assert.HasCount(2, retried);
        CollectionAssert.AreEqual(new[] { "beta.bin", "alpha.txt" }, retried.Select(entry => entry.Name).ToList());
        StringAssert.Contains(center.StatusMessage, "已请求重试 2 条");

        center.SelectedHistoryFilter = center.HistoryFilters.Single(option => option.Value == "completed");
        Assert.AreEqual(0, center.VisibleFailedHistoryCount);
        Assert.IsFalse(center.HasVisibleFailedHistory);
        center.RetryFailedHistoryCommand.Execute(null);
        Assert.HasCount(2, retried);
        StringAssert.Contains(center.StatusMessage, "没有可重试");

        center.SelectedHistoryFilter = center.HistoryFilters[0];
        center.HistoryQuery = "beta";
        Assert.AreEqual(1, center.VisibleFailedHistoryCount);
        Assert.IsTrue(center.HasVisibleFailedHistory);
        Assert.AreEqual(1, center.RetryVisibleFailedHistory());
        Assert.HasCount(3, retried);
        Assert.AreEqual("beta.bin", retried[^1].Name);
        StringAssert.Contains(center.StatusMessage, "已请求重试 1 条");
    }
}
