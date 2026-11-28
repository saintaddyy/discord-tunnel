using Tunnel.Core.Strategies;

namespace Tunnel.Core.Tests.Strategies;

public class HostlistGeneratorTests
{
    [Fact] public void KeepsDiscordEntries_DropsOthers()
    {
        var r = HostlistGenerator.Build(["discord-attachments-uploads-prd.storage.googleapis.com", "youtube.com", "# c", " Discord.GG ", "cloudflare-ech.com"], new(false));
        Assert.Contains("discord-attachments-uploads-prd.storage.googleapis.com", r);
        Assert.DoesNotContain("youtube.com", r);
        Assert.DoesNotContain("cloudflare-ech.com", r);
        Assert.Equal(r.Distinct().Count(), r.Count);
    }

    [Fact] public void CloudflareEch_OnlyWhenFlagged() => Assert.Contains("cloudflare-ech.com", HostlistGenerator.Build([], new(true)));

    [Fact] public void AlwaysHasBaseDomains_Sorted()
    {
        var r = HostlistGenerator.Build([], new(false));
        Assert.Equal(12, r.Count);
        Assert.Contains("discord.media", r);
        Assert.Contains("dis.gd", r);
        Assert.Equal(r.Order(StringComparer.Ordinal), r);
    }

    [Fact] public void Fixture_ListGeneral_HasDiscordEntries() =>
        Assert.True(HostlistGenerator.Build(File.ReadLines("fixtures/zapret/1.10.4/lists/list-general.txt"), new(false)).Count >= 12);

    [Fact] public void Write_CreatesFile_LfNoBom()
    {
        var dir = Path.Combine(Path.GetTempPath(), "Tunnel-test-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "lists"));
            File.WriteAllText(Path.Combine(dir, "lists", "list-general.txt"), "youtube.com\r\ndiscord.com\r\ndiscordapp.io\r\n");
            HostlistGenerator.Write(dir, new(false));
            var bytes = File.ReadAllBytes(Path.Combine(dir, "lists", "tunnel-discord.txt"));
            Assert.NotEqual(0xEF, bytes[0]);
            Assert.DoesNotContain((byte)'\r', bytes);
            var lines = System.Text.Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("discordapp.io", lines);
            Assert.DoesNotContain("youtube.com", lines);
            Assert.Single(Directory.GetFiles(Path.Combine(dir, "lists"), "tunnel-discord*"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
