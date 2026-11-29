using System.Text;

namespace KsefCli.Tests;

/// <summary>
/// Prawa plików (0600) przy zapisie przez <see cref="CliIo"/> oraz przez komendy `get`, `upo` i `show`.
/// </summary>
public class FilePermissionsTests : IDisposable
{
    private const string Nip = "5908996669";
    private const string KsefNumber = "5908996669-20261030-7C4E9AC00000-D0";
    private const string Session = "20261030-SO-394363C000-F9191A9DA9-98";
    private const UnixFileMode Mode0600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode Mode0644 = Mode0600 | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode Mode0755 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private readonly TempDir dir = new();

    public void Dispose() => dir.Dispose();

    [Fact]
    public void WriteFileAtomically_NewFile_HasMode0600()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        string path = dir.File("faktura.xml");
        byte[] content = "<Faktura/>"u8.ToArray();

        CliIo.WriteFileAtomically(path, content);

        Assert.Equal(Mode0600, File.GetUnixFileMode(path));
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void WriteFileAtomically_OverwritesExisting0644File_WithMode0600()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        string path = dir.File("istniejaca.xml");
        File.WriteAllBytes(path, "stare"u8.ToArray());
        File.SetUnixFileMode(path, Mode0644);
        byte[] updated = "<Faktura>nowe</Faktura>"u8.ToArray();

        CliIo.WriteFileAtomically(path, updated);

        Assert.Equal(Mode0600, File.GetUnixFileMode(path));
        Assert.Equal(updated, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void WriteAllBytes_NewFile_HasMode0600()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        string path = dir.File("wynik.html");
        byte[] content = "<html/>"u8.ToArray();

        CliIo.WriteAllBytes(path, content);

        Assert.Equal(Mode0600, File.GetUnixFileMode(path));
        Assert.Equal(content, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public void WriteAllBytes_OverwritesExisting0644File_WithMode0600()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        string path = dir.File("istniejacy.html");
        File.WriteAllBytes(path, "stare"u8.ToArray());
        File.SetUnixFileMode(path, Mode0644);
        byte[] updated = "<html>nowe</html>"u8.ToArray();

        CliIo.WriteAllBytes(path, updated);

        Assert.Equal(Mode0600, File.GetUnixFileMode(path));
        Assert.Equal(updated, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }

    [Fact]
    public async Task Get_ToDirectory_CreatesMode0600Files_WithoutChangingDirectoryPermissions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        using FakeKsef ksef = new();
        ksef.On("GET", $"invoices/ksef/{KsefNumber}", (_, _) => FakeResponse.Xml($"<Faktura>{KsefNumber}</Faktura>"));
        FakeKsef.WriteLoginSession(dir.Path, Nip);
        string outDir = dir.File("faktury");
        Directory.CreateDirectory(outDir);
        File.SetUnixFileMode(outDir, Mode0755);

        CliResult result = await ksef.RunAsync(dir.Path, "get", "-d", outDir, KsefNumber);

        Assert.True(result.ExitCode == 0, result.Stderr);
        string saved = Path.Combine(outDir, $"{KsefNumber}.xml");
        Assert.Equal(Mode0600, File.GetUnixFileMode(saved));
        Assert.Equal(Mode0755, File.GetUnixFileMode(outDir));
        Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));
    }

    [Fact]
    public async Task Upo_ToDirectory_CreatesMode0600Files_WithoutChangingDirectoryPermissions()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        using FakeKsef ksef = new();
        ksef.On("GET", $"sessions/{Session}/invoices/ksef/{KsefNumber}/upo",
            (_, _) => FakeResponse.Xml($"<Potwierdzenie>{KsefNumber}</Potwierdzenie>"));
        FakeKsef.WriteLoginSession(dir.Path, Nip);
        string outDir = dir.File("upo");
        Directory.CreateDirectory(outDir);
        File.SetUnixFileMode(outDir, Mode0755);

        CliResult result = await ksef.RunAsync(dir.Path, "upo", "--session", Session, "-d", outDir, KsefNumber);

        Assert.True(result.ExitCode == 0, result.Stderr);
        string saved = Path.Combine(outDir, $"{KsefNumber}.upo.xml");
        Assert.Equal(Mode0600, File.GetUnixFileMode(saved));
        Assert.Equal(Mode0755, File.GetUnixFileMode(outDir));
        Assert.Empty(Directory.GetFiles(outDir, "*.tmp"));
    }

    [Fact]
    public async Task Show_ToOutputFile_Creates0600_AndOverwrites0644With0600()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "prawa plików tylko na systemach uniksowych");
        byte[] invoice = TestData.ValidInvoice();
        string output = dir.File("podglad.html");

        CliResult created = await Ksef.RunAsync(dir.Path, invoice, "show", "--no-qr", "-o", output);
        Assert.True(created.ExitCode == 0, created.Stderr);
        Assert.Equal(Mode0600, File.GetUnixFileMode(output));

        File.SetUnixFileMode(output, Mode0644);
        CliResult overwritten = await Ksef.RunAsync(dir.Path, invoice, "show", "--no-qr", "-o", output);
        Assert.True(overwritten.ExitCode == 0, overwritten.Stderr);
        Assert.Equal(Mode0600, File.GetUnixFileMode(output));
        Assert.NotEmpty(Encoding.UTF8.GetString(File.ReadAllBytes(output)));
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp"));
    }
}
