using Attoy.Protocols.Ssh;

namespace Attoy.App.Services;

/// <summary>Appends a public key to ~/.ssh/authorized_keys over the active SSH SFTP session.</summary>
public static class AuthorizedKeysDeployer
{
    public const string AuthorizedKeysPath = ".ssh/authorized_keys";

    public static async Task<int> AppendAsync(SshSftpClient sftp, string publicKey, CancellationToken cancellationToken = default)
    {
        var line = (publicKey ?? string.Empty).Trim();
        if (line.Length == 0 || line.Any(char.IsControl) || !line.Contains(' '))
            throw new ArgumentException(Localization.TCurrent("i18n.service.authorized_keys.invalid_public_key"));
        await sftp.CreateDirectoryAsync(".ssh", createParents: true, cancellationToken);
        var existing = string.Empty;
        try { existing = System.Text.Encoding.UTF8.GetString(await sftp.ReadAllBytesAsync(AuthorizedKeysPath, cancellationToken)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { existing = string.Empty; }
        var lines = existing.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        if (lines.Any(item => string.Equals(item, line, StringComparison.Ordinal)))
            return lines.Count;
        var updated = existing.Length == 0
            ? line + "\n"
            : (existing.EndsWith('\n') ? existing : existing + "\n") + line + "\n";
        await sftp.WriteAllBytesAsync(AuthorizedKeysPath, System.Text.Encoding.UTF8.GetBytes(updated), overwrite: true, cancellationToken);
        try { await sftp.SetPermissionsAsync(AuthorizedKeysPath, (uint)(UnixFileMode.UserRead | UnixFileMode.UserWrite)); } catch (Exception) { }
        return lines.Count + 1;
    }
}
