using System.IO;
using System.Text;

namespace Tunnel.App.Install;

/// <summary>
/// One line per failed install / repair / uninstall step in <c>%ProgramData%\Tunnel\logs\install.log</c> (also picked up by the
/// diagnostics zip), so the reason survives after the window is closed. Writing it never fails the caller.
/// </summary>
public static class InstallLog
{
    public const string FileName = "install.log";

    /// <summary><c>ExceptionType: message</c>, followed by every inner exception (ServiceController hides the Win32 reason there).</summary>
    public static string Describe(Exception e)
    {
        var sb = new StringBuilder();
        for (var x = e; x is not null; x = x.InnerException)
        {
            if (sb.Length > 0)
                sb.Append(" ---> ");
            sb.Append(x.GetType().Name).Append(": ").Append(x.Message);
        }
        return OneLine(sb.ToString());
    }

    /// <summary><c>timestamp step error-code detail</c>; the detail is <see cref="Describe"/> of the exception, or "-".</summary>
    public static string FormatLine(DateTimeOffset now, string step, string code, string? detail) =>
        $"{now:yyyy-MM-dd'T'HH:mm:ss.fffzzz} {step} {code} {(string.IsNullOrEmpty(detail) ? "-" : OneLine(detail))}";

    /// <summary>
    /// Appends a line; IO errors are swallowed (the log is a help, not a step). Never through a junction or symlink: the caller is
    /// elevated, and a link in place of the folder or the file would send the write somewhere else.
    /// </summary>
    public static void Append(string logsDir, string line)
    {
        try
        {
            var dir = new DirectoryInfo(logsDir);
            if (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;
            Directory.CreateDirectory(logsDir);
            var file = new FileInfo(Path.Combine(logsDir, FileName));
            if (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return;
            File.AppendAllText(file.FullName, line + Environment.NewLine, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                      or System.Security.SecurityException)
        {
        }
    }

    private static string OneLine(string s) => s.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
}
