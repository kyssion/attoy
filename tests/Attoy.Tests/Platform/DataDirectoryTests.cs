using Attoy.Core.Platform;

namespace Attoy.Tests.Platform;

[TestClass]
public sealed class DataDirectoryTests
{
    [TestMethod]
    public void Explicit_directory_wins_over_portable_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-dd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, DataDirectory.PortableName));
            var exe = Path.Combine(dir, "attoy");
            File.WriteAllText(exe, "");
            var got = DataDirectory.Resolve("/tmp/profile", exe);
            Assert.AreEqual("/tmp/profile", got.Dir);
            Assert.IsFalse(got.Portable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void Portable_folder_next_to_executable_is_detected_when_writable()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-dd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var portable = Path.Combine(dir, DataDirectory.PortableName);
            Directory.CreateDirectory(portable);
            var exe = Path.Combine(dir, "attoy");
            File.WriteAllText(exe, "");
            var got = DataDirectory.Resolve(null, exe);
            Assert.AreEqual(portable, got.Dir);
            Assert.IsTrue(got.Portable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [TestMethod]
    public void No_portable_folder_returns_no_explicit_dir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "attoy-dd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var got = DataDirectory.Resolve(null, Path.Combine(dir, "attoy"));
            Assert.IsNull(got.Dir);
            Assert.IsFalse(got.Portable);
            Assert.IsTrue(DataDirectory.EffectiveDirectory(got).EndsWith("attoy", StringComparison.Ordinal));
        }
        finally { Directory.Delete(dir, true); }
    }
}
