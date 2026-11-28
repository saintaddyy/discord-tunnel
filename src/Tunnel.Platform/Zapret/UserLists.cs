using System.Text;

namespace Tunnel.Platform.Zapret;

/// <summary>Reproduces the user-list side effect of flowseal's <c>service.bat</c> (spec 5), because Tunnel never runs the .bat files.</summary>
public static class UserLists
{
    // Placeholder content copied from Flowseal/zapret-discord-youtube tag 1.10.4, service.bat ":load_user_lists"
    // (lines 116-130): each file is written by cmd "echo", so every line ends with CRLF, ASCII, no BOM.
    private static readonly (string Name, string Content)[] Files =
    [
        ("ipset-exclude-user.txt", "203.0.113.113/32\r\n"),
        ("list-general-user.txt", "# Never leave this file empty\r\ndomain.example.abc\r\n"),
        ("list-exclude-user.txt", "domain.example.abc\r\n"),
    ];

    /// <summary>Creates the missing user lists in <c>&lt;versionDir&gt;\lists</c>. Existing files are never modified.</summary>
    public static void Ensure(string versionDir)
    {
        var lists = Path.Combine(versionDir, "lists");
        Directory.CreateDirectory(lists);
        foreach (var (name, content) in Files)
        {
            var path = Path.Combine(lists, name);
            if (File.Exists(path)) continue;
            try
            {
                using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                fs.Write(Encoding.ASCII.GetBytes(content));
            }
            catch (IOException) when (File.Exists(path))
            {
                // created concurrently: keep it
            }
        }
    }
}
