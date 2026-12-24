using System.Security.Cryptography;
using System.Text;

namespace Attoy.Core.Security;

public enum OtpAlgorithm
{
    Sha1,
    Sha256,
    Sha512,
}

/// <summary>TOTP/HOTP secret parameters (RFC 4226 / RFC 6238).</summary>
public sealed record OtpSecret
{
    public required string Base32Secret { get; init; }
    public int Digits { get; init; } = 6;
    public int Period { get; init; } = 30;
    public OtpAlgorithm Algorithm { get; init; } = OtpAlgorithm.Sha1;
    public string? Issuer { get; init; }
    public string? Account { get; init; }
}

public static class OtpGenerator
{
    public static string ComputeTotp(OtpSecret secret, DateTimeOffset time)
    {
        var period = secret.Period > 0 ? secret.Period : 30;
        var counter = time.ToUnixTimeSeconds() / period;
        return ComputeHotp(secret, counter);
    }

    public static string ComputeHotp(OtpSecret secret, long counter)
    {
        if (secret.Digits is < 6 or > 8) throw new ArgumentOutOfRangeException(nameof(secret), "Otp digits must be 6-8");
        var key = Base32.Decode(secret.Base32Secret);
        if (key.Length == 0) throw new FormatException("OTP secret is empty");
        var counterBytes = new byte[8];
        var value = (ulong)counter;
        for (var i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(value & 0xFF);
            value >>= 8;
        }
        using HMAC hmac = secret.Algorithm switch
        {
            OtpAlgorithm.Sha1 => new HMACSHA1(key),
            OtpAlgorithm.Sha256 => new HMACSHA256(key),
            OtpAlgorithm.Sha512 => new HMACSHA512(key),
            _ => new HMACSHA1(key),
        };
        var hash = hmac.ComputeHash(counterBytes);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) |
                     ((hash[offset + 1] & 0xFF) << 16) |
                     ((hash[offset + 2] & 0xFF) << 8) |
                     (hash[offset + 3] & 0xFF);
        var modulus = (int)Math.Pow(10, secret.Digits);
        return (binary % modulus).ToString(new string('0', secret.Digits));
    }

    public static int RemainingSeconds(OtpSecret secret, DateTimeOffset time)
    {
        var period = secret.Period > 0 ? secret.Period : 30;
        var elapsed = time.ToUnixTimeSeconds() % period;
        if (elapsed < 0) elapsed += period;
        return (int)(period - elapsed);
    }

    /// <summary>Parses otpauth://totp/Issuer:account?secret=...&amp;digits=6&amp;period=30&amp;algorithm=SHA1</summary>
    public static OtpSecret ParseUri(string uriText)
    {
        if (!Uri.TryCreate(uriText.Trim(), UriKind.Absolute, out var uri) || !uri.Scheme.Equals("otpauth", StringComparison.OrdinalIgnoreCase))
            throw new FormatException("not an otpauth:// URI");
        var type = uri.Host.ToLowerInvariant();
        if (type is not ("totp" or "hotp")) throw new FormatException("unsupported OTP type: " + type);
        var query = ParseQuery(uri.Query);
        if (!query.TryGetValue("secret", out var secret) || string.IsNullOrWhiteSpace(secret))
            throw new FormatException("otpauth URI is missing secret");
        var digits = query.TryGetValue("digits", out var digitsText) && int.TryParse(digitsText, out var d) ? d : 6;
        var period = query.TryGetValue("period", out var periodText) && int.TryParse(periodText, out var p) ? p : 30;
        var algorithm = query.TryGetValue("algorithm", out var alg) && alg.Equals("SHA256", StringComparison.OrdinalIgnoreCase)
            ? OtpAlgorithm.Sha256
            : query.TryGetValue("algorithm", out alg) && alg.Equals("SHA512", StringComparison.OrdinalIgnoreCase)
                ? OtpAlgorithm.Sha512
                : OtpAlgorithm.Sha1;
        var label = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
        var colon = label.IndexOf(':');
        var issuer = query.TryGetValue("issuer", out var i) ? i : colon >= 0 ? label[..colon] : null;
        var account = colon >= 0 ? label[(colon + 1)..] : label;
        return new OtpSecret
        {
            Base32Secret = secret.Replace(" ", string.Empty).ToUpperInvariant(),
            Digits = digits,
            Period = period,
            Algorithm = algorithm,
            Issuer = string.IsNullOrWhiteSpace(issuer) ? null : issuer,
            Account = string.IsNullOrWhiteSpace(account) ? null : account,
        };
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = pair.IndexOf('=');
            var key = Uri.UnescapeDataString(eq >= 0 ? pair[..eq] : pair);
            var value = eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..]) : string.Empty;
            result[key] = value;
        }
        return result;
    }
}

public static class Base32
{
    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static byte[] Decode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return [];
        var cleaned = input.Replace(" ", string.Empty).Replace("-", string.Empty).TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>(cleaned.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var ch in cleaned)
        {
            var value = Alphabet.IndexOf(ch);
            if (value < 0) throw new FormatException($"invalid Base32 character: {ch}");
            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                output.Add((byte)((buffer >> bitsLeft) & 0xFF));
            }
        }
        return output.ToArray();
    }
}


/// <summary>Heuristics and code generation for automatically answering OTP/verification prompts.</summary>
public static class OtpPromptHelper
{
    public static bool IsOtpPrompt(string? text) =>
        !string.IsNullOrWhiteSpace(text) &&
        (text.Contains("verification", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("one-time", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("otp", StringComparison.OrdinalIgnoreCase) ||
         text.Contains("验证码", StringComparison.Ordinal) ||
         text.Contains("动态码", StringComparison.Ordinal) ||
         text.Contains("动态口令", StringComparison.Ordinal));

    public static bool TryCompute(string secret, DateTimeOffset now, out string code)
    {
        code = string.Empty;
        if (string.IsNullOrWhiteSpace(secret)) return false;
        try
        {
            var parsed = secret.Trim().StartsWith("otpauth://", StringComparison.OrdinalIgnoreCase)
                ? OtpGenerator.ParseUri(secret.Trim())
                : new OtpSecret { Base32Secret = secret.Replace(" ", string.Empty).Trim().ToUpperInvariant() };
            code = OtpGenerator.ComputeTotp(parsed, now);
            return code.Length is >= 6 and <= 8;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException)
        {
            return false;
        }
    }
}
