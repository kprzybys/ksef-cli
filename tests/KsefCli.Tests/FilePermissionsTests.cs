using System.Diagnostics;
using System.Text;

namespace KsefCli.Tests;

/// <summary>
/// Prawa plików (0600) przy zapisie przez <see cref="CliIo"/> oraz przez komendy `get`, `upo` i `show`,
/// a także zapis bezpośredni do plików specjalnych (`/dev/null`, `/dev/stdout`, FIFO).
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
    public async Task WriteAllBytes_ToFifo_DeliversContentWithoutReplacingFifo()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "FIFO tylko na systemach uniksowych");
        string fifo = dir.File("wyjscie.fifo");
        CreateFifo(fifo);
        byte[] content = "<html>z-potoku</html>"u8.ToArray();

        Task<byte[]> reader = Task.Run(() => File.ReadAllBytes(fifo), TestContext.Current.CancellationToken);
        CliIo.WriteAllBytes(fifo, content);
        byte[] received = await reader.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        Assert.Equal(content, received);
        // FIFO nie został zastąpiony zwykłym plikiem.
        using FileStream probe = new(fifo, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
        Assert.False(probe.CanSeek);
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

    [Fact]
    public async Task Show_ToDevNull_Succeeds()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "pliki specjalne tylko na systemach uniksowych");

        CliResult result = await Ksef.RunAsync(dir.Path, TestData.ValidInvoice(), "show", "--no-qr", "-o", "/dev/null");

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal("", result.Stderr);
        Assert.Empty(result.StdoutBytes);
    }

    [Fact]
    public async Task Show_ToDevStdout_WithRedirectedPipe_WritesToStdout()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "pliki specjalne tylko na systemach uniksowych");
        byte[] invoice = TestData.ValidInvoice();
        CliResult expected = await Ksef.RunAsync(dir.Path, invoice, "show", "--no-qr");
        Assert.True(expected.ExitCode == 0, expected.Stderr);

        CliResult result = await Ksef.RunAsync(dir.Path, invoice, "show", "--no-qr", "-o", "/dev/stdout");

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal("", result.Stderr);
        Assert.Equal(expected.StdoutBytes, result.StdoutBytes);
    }

    [Fact]
    public async Task Show_ToDevStdout_WithRedirectedFile_WritesToFile()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "pliki specjalne tylko na systemach uniksowych");
        string invoicePath = dir.File("faktura.xml");
        File.WriteAllBytes(invoicePath, TestData.ValidInvoice());
        string outputPath = dir.File("stdout.html");
        CliResult expected = await Ksef.RunAsync(dir.Path, "show", "--no-qr", invoicePath);
        Assert.True(expected.ExitCode == 0, expected.Stderr);

        ProcessStartInfo start = new("/bin/sh")
        {
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add($"{Ksef.CommandLine} show --no-qr \"$1\" -o /dev/stdout > \"$2\"");
        start.ArgumentList.Add("_");
        start.ArgumentList.Add(invoicePath);
        start.ArgumentList.Add(outputPath);
        start.Environment["XDG_RUNTIME_DIR"] = dir.Path;

        using Process process = Process.Start(start)!;
        string stderr = await process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.True(process.ExitCode == 0, stderr);
        Assert.Equal("", stderr);
        Assert.Equal(expected.StdoutBytes, await File.ReadAllBytesAsync(outputPath, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Show_ToFifo_DeliversContent()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "FIFO tylko na systemach uniksowych");
        byte[] invoice = TestData.ValidInvoice();
        CliResult expected = await Ksef.RunAsync(dir.Path, invoice, "show", "--no-qr");
        Assert.True(expected.ExitCode == 0, expected.Stderr);
        string fifo = dir.File("show.fifo");
        CreateFifo(fifo);

        Task<byte[]> reader = Task.Run(() => File.ReadAllBytes(fifo), TestContext.Current.CancellationToken);
        CliResult result = await Ksef.RunAsync(dir.Path, invoice, "show", "--no-qr", "-o", fifo);
        byte[] received = await reader.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal("", result.Stderr);
        Assert.Equal(expected.StdoutBytes, received);
    }

    private static void CreateFifo(string path)
    {
        ProcessStartInfo start = new("mkfifo") { RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(path);
        using Process process = Process.Start(start)!;
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"mkfifo: {stderr}");
    }
}
