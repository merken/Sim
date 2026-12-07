using System.Text;

namespace Sim.Api.Security;

/// <summary>
/// Removes control characters and limits the length of values that go into log messages.
/// This prevents log injection (forged log entries through newlines).
/// </summary>
public static class LogSanitizer
{
    private const int MaxLength = 200;

    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        var builder = new StringBuilder(Math.Min(value.Length, MaxLength));
        foreach (var character in value)
        {
            if (builder.Length >= MaxLength)
            {
                builder.Append("...");
                break;
            }

            builder.Append(char.IsControl(character) ? '?' : character);
        }

        return builder.ToString();
    }
}
