using Attoy.App.Services;
using Attoy.App.ViewModels;

namespace Attoy.Tests.App;

[TestClass]
public sealed class S34EditorPreviewDiffTests
{
    private string _dir = null!;
    private LocalFileBackend _local = null!;

    [TestInitialize]
    public void Setup()
    {
        _dir = Path.Combine(Path.GetTempPath(), "attoy-diff-preview-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _local = new LocalFileBackend();
    }

    [TestCleanup]
    public void Cleanup()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    [TestMethod]
    public void Diff_computes_equal_added_removed_with_line_numbers_and_limits()
    {
        var diff = TextDiffService.Compute("a\nb\nc", "a\nx\nc\n");
        Assert.IsFalse(diff.Truncated);
        Assert.AreEqual(1, diff.Added);
        Assert.AreEqual(1, diff.Removed);
        Assert.HasCount(4, diff.Lines);
        Assert.AreEqual(DiffLineKind.Equal, diff.Lines[0].Kind);
        Assert.AreEqual("a", diff.Lines[0].Text);
        Assert.AreEqual(1, diff.Lines[0].OldLineNumber);
        Assert.AreEqual(1, diff.Lines[0].NewLineNumber);
        Assert.AreEqual(DiffLineKind.Removed, diff.Lines[1].Kind);
        Assert.AreEqual("b", diff.Lines[1].Text);
        Assert.AreEqual(2, diff.Lines[1].OldLineNumber);
        Assert.IsNull(diff.Lines[1].NewLineNumber);
        Assert.AreEqual(DiffLineKind.Added, diff.Lines[2].Kind);
        Assert.AreEqual("x", diff.Lines[2].Text);
        Assert.IsNull(diff.Lines[2].OldLineNumber);
        Assert.AreEqual(2, diff.Lines[2].NewLineNumber);
        Assert.AreEqual(DiffLineKind.Equal, diff.Lines[3].Kind);
        Assert.AreEqual(3, diff.Lines[3].OldLineNumber);
        Assert.AreEqual(3, diff.Lines[3].NewLineNumber);
        Assert.AreEqual("-", diff.Lines[1].Prefix);
        Assert.AreEqual("+", diff.Lines[2].Prefix);

        var same = TextDiffService.Compute("a\r\nb\r\n", "a\nb\n");
        Assert.AreEqual(0, same.Added);
        Assert.AreEqual(0, same.Removed);
        Assert.IsTrue(same.Lines.All(line => line.Kind == DiffLineKind.Equal));
        var addedOnly = TextDiffService.Compute(string.Empty, "a\nb\n");
        Assert.AreEqual(2, addedOnly.Added);
        Assert.AreEqual(0, addedOnly.Removed);
        var removedOnly = TextDiffService.Compute("only", string.Empty);
        Assert.AreEqual(0, removedOnly.Added);
        Assert.AreEqual(1, removedOnly.Removed);

        var tooManyLines = string.Join('\n', Enumerable.Repeat("line", TextDiffService.MaxLines + 1));
        var linesLimited = TextDiffService.Compute(string.Empty, tooManyLines);
        Assert.IsTrue(linesLimited.Truncated);
        StringAssert.Contains(linesLimited.Error ?? string.Empty, "20000");
        var tooLarge = new string('a', TextDiffService.MaxBytes + 10);
        var bytesLimited = TextDiffService.Compute(tooLarge, "small");
        Assert.IsTrue(bytesLimited.Truncated);
        StringAssert.Contains(bytesLimited.Error ?? string.Empty, "512");

        var viewModel = new FileDiffViewModel(diff, "sample.txt");
        Assert.AreEqual("差异 · sample.txt", viewModel.Title);
        StringAssert.Contains(viewModel.Summary, "新增 1 行");
        StringAssert.Contains(viewModel.Summary, "删除 1 行");
        Assert.IsTrue(viewModel.HasLines);
    }

    [TestMethod]
    public async Task Editor_compare_with_disk_emits_diff_and_rejects_binary()
    {
        var path = Path.Combine(_dir, "sample.txt");
        await File.WriteAllTextAsync(path, "one\ntwo\n");
        var vm = new FileEditorViewModel(_local, new FileEntry("sample.txt", path, 8, FileEntryKind.File, "rw-r--r--", null));
        await vm.LoadAsync();
        vm.Text = "one\nchanged\ntwo\n";
        DiffResult? received = null;
        var diffEvents = 0;
        vm.DiffRequested += diff => { received = diff; diffEvents++; };
        await vm.CompareWithDiskAsync();
        Assert.IsFalse(vm.HasError, vm.ErrorMessage);
        Assert.AreEqual(1, diffEvents);
        Assert.IsNotNull(received);
        Assert.AreEqual(1, received!.Added);
        Assert.AreEqual(0, received.Removed);
        Assert.IsTrue(received.Lines.Any(line => line.Kind == DiffLineKind.Added && line.Text == "changed"));
        StringAssert.Contains(vm.StatusMessage, "新增 1 行，删除 0 行");
        Assert.AreEqual("one\ntwo\n", await File.ReadAllTextAsync(path));

        vm.Text = "one\n";
        await vm.CompareWithDiskAsync();
        Assert.AreEqual(2, diffEvents);
        Assert.AreEqual(1, received!.Removed);
        Assert.AreEqual(0, received.Added);
        Assert.IsTrue(received.Lines.Any(line => line.Kind == DiffLineKind.Removed && line.Text == "two"));

        var binaryPath = Path.Combine(_dir, "data.bin");
        await File.WriteAllBytesAsync(binaryPath, [1, 0, 2, 3]);
        var binaryVm = new FileEditorViewModel(_local, new FileEntry("data.bin", binaryPath, 4, FileEntryKind.File, "rw-r--r--", null));
        await binaryVm.LoadAsync();
        var events = 0;
        binaryVm.DiffRequested += _ => events++;
        await binaryVm.CompareWithDiskAsync();
        Assert.IsTrue(binaryVm.HasError);
        StringAssert.Contains(binaryVm.ErrorMessage, "二进制");
        Assert.AreEqual(0, events);
    }

    [TestMethod]
    public void Image_probe_reads_png_gif_bmp_jpeg_and_enforces_pixel_and_size_limits()
    {
        Assert.IsTrue(ImagePreviewService.Probe(Png(640, 480), out var png, out var error), error);
        Assert.AreEqual("PNG", png!.Format);
        Assert.AreEqual(640, png.Width);
        Assert.AreEqual(480, png.Height);

        Assert.IsTrue(ImagePreviewService.Probe(Gif(320, 200), out var gif, out error), error);
        Assert.AreEqual("GIF", gif!.Format);
        Assert.AreEqual(320, gif.Width);
        Assert.AreEqual(200, gif.Height);

        Assert.IsTrue(ImagePreviewService.Probe(Bmp(800, 600), out var bmp, out error), error);
        Assert.AreEqual("BMP", bmp!.Format);
        Assert.AreEqual(800, bmp.Width);
        Assert.AreEqual(600, bmp.Height);

        Assert.IsTrue(ImagePreviewService.Probe(Jpeg(1024, 768), out var jpeg, out error), error);
        Assert.AreEqual("JPEG", jpeg!.Format);
        Assert.AreEqual(1024, jpeg.Width);
        Assert.AreEqual(768, jpeg.Height);

        Assert.IsTrue(ImagePreviewService.Probe(Png(4000, 4000), out _, out error), error);
        Assert.IsFalse(ImagePreviewService.Probe(Png(4001, 4000), out _, out error));
        StringAssert.Contains(error, "1600 万像素上限");
        Assert.IsFalse(ImagePreviewService.Probe([1, 2, 3, 4], out _, out error));
        StringAssert.Contains(error, "不支持的图片格式");
        Assert.IsFalse(ImagePreviewService.Probe([], out _, out error));
        StringAssert.Contains(error, "为空");
        Assert.IsFalse(ImagePreviewService.Probe(new byte[ImagePreviewService.MaxBytes + 1], out _, out error));
        StringAssert.Contains(error, "MiB 上限");
    }

    [TestMethod]
    public async Task Image_load_reads_backend_file_and_rejects_invalid_or_huge_images()
    {
        var pngPath = Path.Combine(_dir, "pic.png");
        var pngBytes = Png(320, 200);
        await File.WriteAllBytesAsync(pngPath, pngBytes);
        var data = await ImagePreviewService.LoadAsync(_local,
            new FileEntry("pic.png", pngPath, pngBytes.Length, FileEntryKind.File, "rw-r--r--", null));
        Assert.AreEqual("PNG", data.Info.Format);
        Assert.AreEqual(320, data.Info.Width);
        Assert.AreEqual(200, data.Info.Height);
        CollectionAssert.AreEqual(pngBytes, data.Bytes);

        var invalidPath = Path.Combine(_dir, "bad.png");
        await File.WriteAllTextAsync(invalidPath, "not-an-image");
        var invalid = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ImagePreviewService.LoadAsync(_local,
            new FileEntry("bad.png", invalidPath, 12, FileEntryKind.File, "rw-r--r--", null)));
        StringAssert.Contains(invalid.Message, "不支持的图片格式");

        var hugePath = Path.Combine(_dir, "huge.png");
        var hugeBytes = Png(5000, 5000);
        await File.WriteAllBytesAsync(hugePath, hugeBytes);
        var huge = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => ImagePreviewService.LoadAsync(_local,
            new FileEntry("huge.png", hugePath, hugeBytes.Length, FileEntryKind.File, "rw-r--r--", null)));
        StringAssert.Contains(huge.Message, "1600 万像素上限");

        Assert.IsTrue(ImagePreviewService.LooksLikeImageName("A.PNG"));
        Assert.IsTrue(ImagePreviewService.LooksLikeImageName("photo.jpeg"));
        Assert.IsTrue(ImagePreviewService.LooksLikeImageName("anim.gif"));
        Assert.IsTrue(ImagePreviewService.LooksLikeImageName("bitmap.bmp"));
        Assert.IsFalse(ImagePreviewService.LooksLikeImageName("notes.txt"));
        Assert.IsFalse(ImagePreviewService.LooksLikeImageName("modern.webp"));
    }

    private static byte[] Png(int width, int height)
    {
        var bytes = new byte[24];
        byte[] signature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        signature.CopyTo(bytes, 0);
        bytes[12] = (byte)'I';
        bytes[13] = (byte)'H';
        bytes[14] = (byte)'D';
        bytes[15] = (byte)'R';
        bytes[16] = (byte)(width >> 24);
        bytes[17] = (byte)(width >> 16);
        bytes[18] = (byte)(width >> 8);
        bytes[19] = (byte)width;
        bytes[20] = (byte)(height >> 24);
        bytes[21] = (byte)(height >> 16);
        bytes[22] = (byte)(height >> 8);
        bytes[23] = (byte)height;
        return bytes;
    }

    private static byte[] Gif(int width, int height)
    {
        var bytes = new byte[12];
        "GIF89a"u8.CopyTo(bytes);
        bytes[6] = (byte)width;
        bytes[7] = (byte)(width >> 8);
        bytes[8] = (byte)height;
        bytes[9] = (byte)(height >> 8);
        return bytes;
    }

    private static byte[] Bmp(int width, int height)
    {
        var bytes = new byte[26];
        bytes[0] = (byte)'B';
        bytes[1] = (byte)'M';
        bytes[14] = 40;
        bytes[18] = (byte)width;
        bytes[19] = (byte)(width >> 8);
        bytes[20] = (byte)(width >> 16);
        bytes[21] = (byte)(width >> 24);
        bytes[22] = (byte)height;
        bytes[23] = (byte)(height >> 8);
        bytes[24] = (byte)(height >> 16);
        bytes[25] = (byte)(height >> 24);
        return bytes;
    }

    private static byte[] Jpeg(int width, int height)
    {
        var bytes = new byte[32];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        bytes[2] = 0xFF;
        bytes[3] = 0xC0;
        bytes[4] = 0x00;
        bytes[5] = 0x11;
        bytes[6] = 8;
        bytes[7] = (byte)(height >> 8);
        bytes[8] = (byte)height;
        bytes[9] = (byte)(width >> 8);
        bytes[10] = (byte)width;
        return bytes;
    }
}
