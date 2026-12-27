using System.Text;
using System.Text.RegularExpressions;

namespace Attoy.App.Services;

/// <summary>Writes terminal output to a local text file with optional size rotation.</summary>
public sealed partial class TerminalOutputLogger : IDisposable
{
    private readonly string _path;
    private readonly long _maxBytes;
    private readonly bool _timestamp;
    private readonly int _keepFiles;
    private readonly object _sync = new();
    private StreamWriter? _writer;
    private long _written;
    private bool _atLineStart = true;

    public TerminalOutputLogger(string path, long maxBytes = 4 * 1024 * 1024, bool timestamp = false, int keepFiles = 4)
    {
        _path = Path.GetFullPath(path);
        _maxBytes = Math.Max(4096, maxBytes);
        _timestamp = timestamp;
        _keepFiles = Math.Clamp(keepFiles, 1, 100);
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        Open();
    }

    public string FilePath => _path;

    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        text = StripAnsi(text);
        if (text.Length == 0) return;
        lock (_sync)
        {
            if (_writer is null) return;
            try
            {
                if (_written + Encoding.UTF8.GetByteCount(text) > _maxBytes) Rotate();
                if (_timestamp)
                {
                    var parts = text.Split('\n');
                    for (var i = 0; i < parts.Length; i++)
                    {
                        if (i > 0)
                        {
                            _writer.Write('\n');
                            _atLineStart = true;
                        }
                        if (parts[i].Length == 0) continue;
                        if (_atLineStart)
                        {
                            _writer.Write($"[{DateTime.Now:HH:mm:ss.fff}] ");
                            _atLineStart = false;
                        }
                        _writer.Write(parts[i]);
                    }
                }
                else
                {
                    _writer.Write(text);
                }
                _writer.Flush();
                _written += Encoding.UTF8.GetByteCount(text);
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }
    }

    private void Open()
    {
        _writer = new StreamWriter(new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
        _written = 0;
        _atLineStart = true;
    }

    private void Rotate()
    {
        _writer?.Dispose();
        for (var i = _keepFiles; i >= 1; i--)
        {
            var old = i == 1 ? _path : $"{_path}.{i - 1}";
            var target = $"{_path}.{i}";
            if (!File.Exists(old)) continue;
            if (File.Exists(target)) File.Delete(target);
            File.Move(old, target);
        }
        Open();
    }

    public void Dispose()
    {
        lock (_sync)
        {
            try { _writer?.Dispose(); } catch (Exception) { }
            _writer = null;
        }
    }

    public static string StripAnsi(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var value = OscRegex().Replace(text, string.Empty);
        value = CsiRegex().Replace(value, string.Empty);
        value = value.Replace("\u001b", string.Empty);
        return value;
    }

    [GeneratedRegex(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)")]
    private static partial Regex OscRegex();

    [GeneratedRegex(@"\x1b\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex CsiRegex();
}
