using System.IO;
using Tunnel.App.SystemActions;

namespace Tunnel.App.Tests.SystemActions;

public class DiagnosticsCopierTests
{
    [Fact]
    public void CopiesIntoDesktop_WithUniqueName_RefusesOutsidePaths()
    {
        var temp = Directory.CreateTempSubdirectory("tunnel-diag-").FullName;
        try
        {
            var diag = Directory.CreateDirectory(Path.Combine(temp, "diagnostics")).FullName;
            var desktop = Path.Combine(temp, "Desktop");
            var zip = Path.Combine(diag, "tunnel-diagnostics-1.zip");
            File.WriteAllBytes(zip, [1, 2, 3]);

            var first = DiagnosticsCopier.CopyToDesktop(zip, diag, desktop);
            var second = DiagnosticsCopier.CopyToDesktop(zip, diag, desktop);
            Assert.Equal(Path.Combine(desktop, "tunnel-diagnostics-1.zip"), first);
            Assert.Equal(Path.Combine(desktop, "tunnel-diagnostics-1 (2).zip"), second);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(second));

            var outside = Path.Combine(temp, "secret.zip");
            File.WriteAllBytes(outside, [9]);
            Assert.Throws<InvalidDataException>(() => DiagnosticsCopier.CopyToDesktop(outside, diag, desktop));
            Assert.Throws<InvalidDataException>(() => DiagnosticsCopier.CopyToDesktop(Path.Combine(diag, "..", "secret.zip"), diag, desktop));
            Assert.Throws<InvalidDataException>(() => DiagnosticsCopier.CopyToDesktop(Path.Combine(diag, "x.txt"), diag, desktop));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }
}
