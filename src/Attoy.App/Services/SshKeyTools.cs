using System.Diagnostics;
using System.Text;

namespace Attoy.App.Services;

/// <summary>OpenSSH key helpers backed by the platform ssh-keygen CLI (generation and public derivation).</summary>
public static class SshKeyTools
{
    public static string? FindSshKeygen()
    {
        var exe = OperatingSystem.IsWindows() ? "ssh-keygen.exe" : "ssh-keygen";
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, exe);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static async Task<(string PrivateKey, string PublicKey)> GenerateEd25519Async(string comment = "attoy")
    {
        var keygen = FindSshKeygen() ?? throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_key.keygen_missing_import"));
        var dir = Path.Combine(Path.GetTempPath(), "attoy-keygen-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyPath = Path.Combine(dir, "id_ed25519");
        try
        {
            var (code, _, stderr) = await RunAsync(keygen, ["-q", "-t", "ed25519", "-N", string.Empty, "-C", comment, "-f", keyPath], null);
            if (code != 0) throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ssh_key.generate_failed", stderr.Trim()));
            var privateKey = await File.ReadAllTextAsync(keyPath);
            var publicKey = (await File.ReadAllTextAsync(keyPath + ".pub")).Trim();
            return (privateKey, publicKey);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    public static async Task<string> DerivePublicKeyAsync(string privateKeyText, string? passphrase = null)
    {
        if (string.IsNullOrWhiteSpace(privateKeyText) || !privateKeyText.Contains("PRIVATE KEY", StringComparison.Ordinal))
            throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_key.invalid_private_key"));
        var keygen = FindSshKeygen() ?? throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_key.keygen_missing_derive"));
        var dir = Path.Combine(Path.GetTempPath(), "attoy-keypub-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var keyPath = Path.Combine(dir, "key");
        try
        {
            await File.WriteAllTextAsync(keyPath, privateKeyText);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var (code, stdout, stderr) = await RunAsync(keygen, ["-y", "-P", passphrase ?? string.Empty, "-f", keyPath], null);
            if (code != 0) throw new InvalidOperationException(Localization.FormatCurrent("i18n.service.ssh_key.parse_failed", stderr.Trim()));
            var publicKey = stdout.Trim().Split('\n').FirstOrDefault()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(publicKey)) throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_key.derive_empty"));
            return publicKey;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    public static string KeyTypeOf(string publicKey)
    {
        var parts = publicKey.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 ? parts[0] : string.Empty;
    }

    public static string CommentOf(string publicKey)
    {
        var parts = publicKey.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 3 ? string.Join(' ', parts[2..]) : string.Empty;
    }

    private static async Task<(int Code, string StdOut, string StdErr)> RunAsync(string fileName, string[] args, string? stdin)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = Process.Start(psi) ?? throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_key.start_failed"));
        if (stdin is not null) await process.StandardInput.WriteAsync(stdin);
        process.StandardInput.Close();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(true); } catch (Exception) { }
            throw new InvalidOperationException(Localization.TCurrent("i18n.service.ssh_key.timeout"));
        }
        return (process.ExitCode, await stdoutTask, await stderrTask);
    }
}
