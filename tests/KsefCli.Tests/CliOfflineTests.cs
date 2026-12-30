using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace KsefCli.Tests;

/// <summary>Zachowanie komend bez sieci: co idzie na stdout, co na stderr, kody wyjścia, stdin.</summary>
public class CliOfflineTests : IDisposable
{
    private readonly TempDir dir = new();

    public void Dispose() => dir.Dispose();

    private string WriteFile(string name, byte[] content)
    {
        string path = dir.File(name);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] WithBom(byte[] content) => [.. TestData.Bom, .. content];

    // --- język komunikatów ---

    // Teksty System.CommandLine: `ksef` działa bez ICU, więc bez kultury ustawionej w Program.cs byłyby po angielsku.
    [Theory]
    [InlineData("C.UTF-8")]
    [InlineData("en_US.UTF-8")]
    [InlineData("pl_PL.UTF-8")]
    public async Task ParserMessages_ArePolishRegardlessOfSystemLanguage(string locale)
    {
        Dictionary<string, string> environment = new() { ["LANG"] = locale, ["LC_ALL"] = locale, ["LANGUAGE"] = "" };

        CliResult help = await Ksef.RunAsync(dir.Path, null, environment, "send", "--help");
        CliResult unknown = await Ksef.RunAsync(dir.Path, null, environment, "nieznane");

        Assert.Equal(0, help.ExitCode);
        Assert.Contains("Użycie:", help.Stdout, StringComparison.Ordinal);
        Assert.Contains("Opcje:", help.Stdout, StringComparison.Ordinal);
        Assert.NotEqual(0, unknown.ExitCode);
        Assert.Contains("Nierozpoznane polecenie", unknown.Stderr, StringComparison.Ordinal);
    }

    // --- validate ---

    [Fact]
    public async Task Validate_ValidFile_IsSilentAndSucceeds()
    {
        string file = WriteFile("ok.xml", TestData.ValidInvoice());

        CliResult result = await Ksef.RunAsync(dir.Path, "validate", file);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdoutBytes);
        Assert.Empty(result.Stderr);
    }

    [Fact]
    public async Task Validate_Verbose_ListsValidFiles()
    {
        string file = WriteFile("ok.xml", TestData.ValidInvoice());

        CliResult result = await Ksef.RunAsync(dir.Path, "validate", "-v", file);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"{file}: OK\n", result.Stdout);
    }

    [Fact]
    public async Task Validate_InvalidFile_ReportsCompilerStyleErrorsOnStderr()
    {
        string file = WriteFile("bom.xml", WithBom(TestData.ValidInvoice()));

        CliResult result = await Ksef.RunAsync(dir.Path, "validate", file);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdoutBytes);
        Assert.StartsWith($"{file}:1:1: KSeF błąd: ", result.Stderr);
        Assert.Contains("BOM", result.Stderr);
    }

    [Fact]
    public async Task Validate_ReadsStdinWhenNoFileOrDash()
    {
        byte[] invalid = WithBom(TestData.ValidInvoice());

        CliResult implicitStdin = await Ksef.RunAsync(dir.Path, invalid, "validate");
        CliResult dash = await Ksef.RunAsync(dir.Path, TestData.ValidInvoice(), "validate", "-v", "-");

        Assert.Equal(1, implicitStdin.ExitCode);
        Assert.StartsWith("<stdin>:1:1:", implicitStdin.Stderr);
        Assert.Equal(0, dash.ExitCode);
        Assert.Equal("<stdin>: OK\n", dash.Stdout);
    }

    [Fact]
    public async Task Validate_MixedFiles_FailsAndReportsOnlyInvalidOne()
    {
        string ok = WriteFile("ok.xml", TestData.ValidInvoice());
        string bad = WriteFile("bad.xml", Encoding.UTF8.GetBytes("<Faktura/>"));

        CliResult result = await Ksef.RunAsync(dir.Path, "validate", ok, bad);

        Assert.Equal(1, result.ExitCode);
        Assert.DoesNotContain(ok, result.Stderr);
        Assert.Contains($"{bad}:", result.Stderr);
    }

    [Fact]
    public async Task Validate_Json_DescribesEveryFile()
    {
        string ok = WriteFile("ok.xml", TestData.ValidInvoice());
        string bad = WriteFile("bom.xml", WithBom(TestData.ValidInvoice()));

        CliResult result = await Ksef.RunAsync(dir.Path, "validate", "--json", ok, bad);

        Assert.Equal(1, result.ExitCode);
        using JsonDocument json = JsonDocument.Parse(result.Stdout);
        JsonElement[] files = [.. json.RootElement.EnumerateArray()];
        Assert.Equal(2, files.Length);
        Assert.True(files[0].GetProperty("valid").GetBoolean());
        Assert.Empty(files[0].GetProperty("errors").EnumerateArray());
        Assert.False(files[1].GetProperty("valid").GetBoolean());
        JsonElement error = files[1].GetProperty("errors")[0];
        Assert.Equal("KSeF", error.GetProperty("source").GetString());
        Assert.Equal("Error", error.GetProperty("severity").GetString());
        Assert.Contains("BOM", error.GetProperty("message").GetString());
        Assert.Contains("się", result.Stdout); // polskie znaki wprost, nie \uXXXX
    }

    [Fact]
    public async Task Validate_VatMismatch_WarnsButSucceeds()
    {
        string file = WriteFile("vat.xml", TestData.WithVatMismatch(TestData.ValidInvoice()));

        CliResult text = await Ksef.RunAsync(dir.Path, "validate", file);
        CliResult json = await Ksef.RunAsync(dir.Path, "validate", "--json", file);

        Assert.Equal(0, text.ExitCode);
        Assert.StartsWith($"{file}:", text.Stderr);
        Assert.Contains("KSeF ostrzeżenie: P_14_1 = 10.10", text.Stderr);
        Assert.Equal(0, json.ExitCode);
        using JsonDocument parsed = JsonDocument.Parse(json.Stdout);
        JsonElement result = parsed.RootElement[0];
        Assert.True(result.GetProperty("valid").GetBoolean());
        JsonElement warning = Assert.Single(result.GetProperty("errors").EnumerateArray());
        Assert.Equal("Warning", warning.GetProperty("severity").GetString());
        Assert.False(warning.TryGetProperty("isBlocking", out _));
    }

    [Fact]
    public async Task Validate_MissingFile_ReportsAndFails()
    {
        string ok = WriteFile("ok.xml", TestData.ValidInvoice());
        string missing = dir.File("brak.xml");

        CliResult result = await Ksef.RunAsync(dir.Path, "validate", missing, ok);

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith($"ksef: {missing}:", result.Stderr);
    }

    // --- show ---

    [Fact]
    public async Task Show_WritesHtmlWithoutBomToStdout()
    {
        string file = WriteFile("ok.xml", TestData.ValidInvoice());

        CliResult result = await Ksef.RunAsync(dir.Path, "show", file);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.False(result.StdoutBytes.AsSpan().StartsWith(TestData.Bom));
        Assert.StartsWith("<!DOCTYPE html", result.Stdout);
        Assert.Contains("1111111111", result.Stdout);
    }

    [Fact]
    public async Task Show_ReadsStdinAndWritesOutputFile()
    {
        string output = dir.File("f.html");

        CliResult result = await Ksef.RunAsync(dir.Path, TestData.ValidInvoice(), "show", "-o", output);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdoutBytes);
        Assert.Contains("e-FAKTURA KSeF", File.ReadAllText(output));
    }

    [Fact]
    public async Task Show_BrokenXml_FailsWithoutPartialOutput()
    {
        string output = dir.File("f.html");

        CliResult toStdout = await Ksef.RunAsync(dir.Path, "<a>"u8.ToArray(), "show");
        CliResult toFile = await Ksef.RunAsync(dir.Path, "<a>"u8.ToArray(), "show", "-o", output);

        Assert.Equal(1, toStdout.ExitCode);
        Assert.Empty(toStdout.StdoutBytes);
        Assert.StartsWith("ksef: <stdin>:", toStdout.Stderr);
        Assert.Equal(1, toFile.ExitCode);
        Assert.False(File.Exists(output));
    }

    // --- cert new ---

    [Fact]
    public async Task CertNew_WritesPersonalCertificateWithKeyToStdout()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", "5908996669");

        Assert.Equal(0, result.ExitCode);
        using X509Certificate2 cert = X509Certificate2.CreateFromPem(result.Stdout, result.Stdout);
        Assert.True(cert.HasPrivateKey);
        Assert.Contains("SERIALNUMBER=TINPL-5908996669", cert.Subject);
        Assert.Contains("C=PL", cert.Subject);
        Assert.True(cert.NotAfter > DateTime.Now.AddYears(1));
    }

    [Fact]
    public async Task CertNew_Seal_UsesOrganizationIdentifier()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "cert", "new", "--seal", "--nip", "5908996669");

        Assert.Equal(0, result.ExitCode);
        using X509Certificate2 cert = X509Certificate2.CreateFromPem(result.Stdout, result.Stdout);
        // Po OID, nie po tekście Subject: macOS wypisuje go jako „OID.2.5.4.97=…”, Linux jako „organizationIdentifier=…”.
        Assert.Contains(cert.SubjectName.EnumerateRelativeDistinguishedNames(),
            rdn => rdn.GetSingleElementType().Value == "2.5.4.97" && rdn.GetSingleElementValue() == "VATPL-5908996669");
    }

    [Fact]
    public async Task CertNew_OutputFile_IsPrivateAndNeverOverwritten()
    {
        string pem = dir.File("cert.pem");

        CliResult first = await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", "5908996669", "-o", pem);
        byte[] content = File.ReadAllBytes(pem);
        CliResult second = await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", "5908996669", "-o", pem);

        Assert.Equal(0, first.ExitCode);
        Assert.Empty(first.StdoutBytes);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(pem));
        Assert.Equal(1, second.ExitCode);
        Assert.Contains("already exists", second.Stderr);
        Assert.Equal(content, File.ReadAllBytes(pem));
    }

    [Theory]
    [InlineData("1234567890")]
    [InlineData("abc")]
    public async Task CertNew_RejectsInvalidNip(string nip)
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", nip);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Niepoprawny NIP", result.Stderr);
        Assert.DoesNotContain("PRIVATE KEY", result.Stdout);
    }

    [Fact]
    public async Task CertNew_RefusesToPrintKeyOnTerminal()
    {
        // `script` daje procesowi pseudoterminal jako stdout.
        // Ksef.CommandLine: przy make test-aot sprawdza binarkę AOT, nie ksef.dll.
        CliResult result = await RunInPseudoTerminalAsync($"{Ksef.CommandLine} cert new --nip 5908996669");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("nie wypiszę klucza prywatnego na terminal", result.Stdout);
        Assert.DoesNotContain("PRIVATE KEY", result.Stdout);
    }

    // --- sesje bez sieci ---

    [Fact]
    public async Task Session_NoSessions_FailsQuietly()
    {
        CliResult text = await Ksef.RunAsync(dir.Path, "session");
        CliResult json = await Ksef.RunAsync(dir.Path, "session", "--json");

        Assert.Equal(1, text.ExitCode);
        Assert.Empty(text.StdoutBytes);
        Assert.Equal(1, json.ExitCode);
        Assert.Equal("[]", json.Stdout.Trim());
    }

    [Fact]
    public async Task Logout_NoSession_ExplainsHowToLogIn()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "logout");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("ksef login", result.Stderr);
    }

    [Fact]
    public async Task Login_GarbageCertificate_FailsBeforeContactingKsef()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "abc"u8.ToArray(), "login", "--nip", "5908996669", "--cert", "-");

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith("ksef: <stdin>: nie udało się wczytać certyfikatu", result.Stderr);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "ksef")));
    }

    [Fact]
    public async Task Login_CertificateWithoutKey_Fails()
    {
        CliResult generated = await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", "5908996669");
        string certOnly = generated.Stdout[..(generated.Stdout.IndexOf("-----END CERTIFICATE-----", StringComparison.Ordinal) + "-----END CERTIFICATE-----".Length)];

        CliResult result = await Ksef.RunAsync(dir.Path, Encoding.ASCII.GetBytes(certOnly), "login", "--nip", "5908996669", "--cert", "-");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("nie udało się wczytać certyfikatu z kluczem", result.Stderr);
    }

    [Fact]
    public async Task List_NoSession_ExplainsHowToLogIn()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "list");

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdoutBytes);
        Assert.Contains("ksef login", result.Stderr);
    }

    [Theory]
    [InlineData("--from", "wczoraj")]
    [InlineData("--to", "2026-02-30")]
    public async Task List_InvalidDate_IsRejected(string option, string value)
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "list", option, value);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"Niepoprawna data: {value}", result.Stderr);
    }

    [Fact]
    public async Task List_FromAfterTo_IsRejectedBeforeContactingKsef()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "list", "--from", "2026-11-01", "--to", "2026-10-01");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("późniejsza", result.Stderr);
    }

    [Theory]
    [InlineData("--subject", "nabywca")]
    [InlineData("--date-type", "wystawienia")]
    public async Task List_UnknownChoice_IsRejected(string option, string value)
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "list", option, value);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(value, result.Stderr);
    }

    [Fact]
    public async Task Send_InvalidFile_SendsNothingAndNeedsNoSession()
    {
        // Brak sesji, a i tak błąd dotyczy pliku: kontrola lokalna jest przed kontaktem z KSeF.
        string ok = WriteFile("ok.xml", TestData.ValidInvoice());
        string bad = WriteFile("bom.xml", WithBom(TestData.ValidInvoice()));

        CliResult result = await Ksef.RunAsync(dir.Path, "send", ok, bad);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdoutBytes);
        Assert.StartsWith($"{bad}:1:1: KSeF błąd:", result.Stderr);
        Assert.Contains("nic nie wysłano", result.Stderr);
        Assert.DoesNotContain("ksef login", result.Stderr);
    }

    [Fact]
    public async Task Send_MissingFile_SendsNothing()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "send", dir.File("brak.xml"));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("nic nie wysłano", result.Stderr);
    }

    [Fact]
    public async Task Send_ValidFileWithoutSession_ExplainsHowToLogIn()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, TestData.ValidInvoice(), "send");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("ksef login", result.Stderr);
    }

    private const string KsefNumberA = "5908996669-20261030-7A9B0D000000-89";
    private const string KsefNumberB = "5908996669-20261030-7A9B1AC00000-98";

    [Fact]
    public async Task Get_NoNumbers_Fails()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, ""u8.ToArray(), "get");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("brak numerów KSeF", result.Stderr);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("5908996669-20261030-7A9B0D000000")] // bez sumy kontrolnej
    [InlineData("1000000006-20261030-7A9B0D000000-89")] // NIP spoza wzorca KSeF
    public async Task Get_InvalidKsefNumber_IsRejectedBeforeContactingKsef(string number)
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "get", number);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains($"niepoprawny numer KSeF: {number}", result.Stderr);
    }

    [Fact]
    public async Task Get_SeveralNumbersToStdout_RequiresDirectory()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "get", KsefNumberA, KsefNumberB);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("-d", result.Stderr);
    }

    [Fact]
    public async Task Get_AllAlreadyDownloaded_NeedsNeitherSessionNorNetwork()
    {
        // Wejście w formacie `ksef list` (TSV): numer KSeF w pierwszej kolumnie, powtórka i pusty wiersz.
        string target = Path.Combine(dir.Path, "faktury");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, KsefNumberA + ".xml"), "<a/>");
        File.WriteAllText(Path.Combine(target, KsefNumberB + ".xml"), "<b/>");
        byte[] tsv = Encoding.UTF8.GetBytes($"{KsefNumberB}\tFV/2\n\n{KsefNumberA}\tFV/1\n{KsefNumberB}\tFV/2\n");

        CliResult result = await Ksef.RunAsync(dir.Path, tsv, "get", "-d", target);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.Equal($"{target}/{KsefNumberB}.xml\n{target}/{KsefNumberA}.xml\n", result.Stdout);
        Assert.Equal("<a/>", File.ReadAllText(Path.Combine(target, KsefNumberA + ".xml")));
    }

    [Fact]
    public async Task Get_MissingFileWithoutSession_ExplainsHowToLogIn()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "get", "-d", Path.Combine(dir.Path, "nowy"), KsefNumberA);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("ksef login", result.Stderr);
        Assert.True(Directory.Exists(Path.Combine(dir.Path, "nowy")));
    }

    // --- błędy środowiska: zawsze `ksef: …`, nigdy zrzut stosu ---

    private static void AssertCleanError(CliResult result)
    {
        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith("ksef: ", result.Stderr);
        Assert.DoesNotContain("Unhandled exception", result.Stderr);
        Assert.DoesNotContain("   at ", result.Stderr);
    }

    [Fact]
    public async Task CorruptedSessionFile_IsReportedWithPath()
    {
        Directory.CreateDirectory(Path.Combine(dir.Path, "ksef"));
        string broken = Path.Combine(dir.Path, "ksef", "test-5908996669.json");
        File.WriteAllText(broken, "{ niedokończony");

        CliResult session = await Ksef.RunAsync(dir.Path, "session");
        CliResult list = await Ksef.RunAsync(dir.Path, "list");

        AssertCleanError(session);
        Assert.Contains(broken, session.Stderr);
        Assert.Contains("usuń go", session.Stderr);
        AssertCleanError(list);
    }

    [Fact]
    public async Task Get_DirectoryIsAFile_FailsCleanly()
    {
        string file = WriteFile("plik", [1]);

        AssertCleanError(await Ksef.RunAsync(dir.Path, "get", "-d", file, KsefNumberA));
    }

    [Fact]
    public async Task Upo_DirectoryIsAFile_FailsCleanly()
    {
        // Bez sesji błąd sesji wyprzedza katalog — tu ważne tylko, że nie ma zrzutu stosu.
        string file = WriteFile("plik", [1]);

        AssertCleanError(await Ksef.RunAsync(dir.Path, "upo", "-d", file, "--session", "20261030-SO-394363C000-F9191A9DA9-98", KsefNumberA));
    }

    [Fact]
    public async Task CertNew_UnwritableOutput_FailsCleanly()
    {
        AssertCleanError(await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", "5908996669", "-o", "/proc/ksef-test.pem"));
        AssertCleanError(await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", "5908996669", "-o", Path.Combine(dir.Path, "brak", "c.pem")));
    }

    [Fact]
    public async Task Show_UnwritableOutput_FailsCleanly()
    {
        AssertCleanError(await Ksef.RunAsync(dir.Path, TestData.ValidInvoice(), "show", "-o", "/proc/ksef-test.html"));
    }

    [Fact]
    public async Task Login_WithoutRuntimeDir_FailsBeforeContactingKsef()
    {
        // Pusty XDG_RUNTIME_DIR (na macOS TMPDIR): błąd przed odczytem certyfikatu (garbage na stdin by go inaczej
        // zgłosił) i przed siecią.
        CliResult result = await Ksef.RunAsync("", "abc"u8.ToArray(), new Dictionary<string, string> { ["TMPDIR"] = "" },
            "login", "--nip", "5908996669", "--cert", "-");

        AssertCleanError(result);
        Assert.Contains(OperatingSystem.IsMacOS() ? "TMPDIR" : "XDG_RUNTIME_DIR", result.Stderr);
    }

    // --- środowiska i pierwsze uruchomienie ---

    private static Dictionary<string, string> KsefEnv(string value) => new() { ["KSEF_ENV"] = value };

    [Fact]
    public async Task NoCommand_ShowsFirstStepsWithEnvironmentsExplained()
    {
        CliResult result = await Ksef.RunAsync(dir.Path);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.Stderr);
        Assert.Contains("ksef -e prod …   PRODUKCJA, prawdziwe faktury", result.Stdout);
        Assert.Contains("piaskownica MF", result.Stdout);
        Assert.Contains("KSEF_ENV", result.Stdout);
        Assert.Contains("ksef -e prod login --nip <NIP> --token-file", result.Stdout);
    }

    [Fact]
    public async Task Session_WithoutEnvironment_ListsAllEnvironmentsWithDescription()
    {
        FakeKsef.WriteLoginSession(dir.Path, "1234563218", "prod");
        FakeKsef.WriteLoginSession(dir.Path, "5908996669", "test");

        CliResult all = await Ksef.RunAsync(dir.Path, "session");
        CliResult test = await Ksef.RunAsync(dir.Path, "session", "-e", "test");

        Assert.Equal(0, all.ExitCode);
        string[] lines = all.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("prod\t1234563218\t", lines[0], StringComparison.Ordinal);
        Assert.EndsWith("\tPRODUKCJA, prawdziwe faktury", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("test\t5908996669\t", lines[1], StringComparison.Ordinal);
        Assert.Single(test.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task KsefEnv_SelectsEnvironment_AndExplicitFlagWins()
    {
        FakeKsef.WriteLoginSession(dir.Path, "1234563218", "prod");

        CliResult fromVariable = await Ksef.RunAsync(dir.Path, null, KsefEnv("prod"), "session");
        CliResult flagWins = await Ksef.RunAsync(dir.Path, null, KsefEnv("prod"), "session", "-e", "test");

        Assert.Equal(0, fromVariable.ExitCode);
        Assert.StartsWith("prod\t1234563218\t", fromVariable.Stdout, StringComparison.Ordinal);
        Assert.Equal(1, flagWins.ExitCode);
        Assert.Empty(flagWins.StdoutBytes);
    }

    [Fact]
    public async Task KsefEnv_Unknown_IsRejectedWithVariableName()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, null, KsefEnv("prd"), "session");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Nieznane środowisko: KSEF_ENV=prd. Dozwolone: test, demo, prod.", result.Stderr);
    }

    [Fact]
    public async Task NoSession_PointsToSessionInOtherEnvironment()
    {
        FakeKsef.WriteLoginSession(dir.Path, "1234563218", "prod");

        CliResult result = await Ksef.RunAsync(dir.Path, "list");

        AssertCleanError(result);
        Assert.Contains("Brak sesji w środowisku test (piaskownica MF, fikcyjne dane)", result.Stderr);
        Assert.Contains("Masz sesję w: prod (NIP 1234563218) — dodaj -e prod albo ustaw KSEF_ENV=prod.", result.Stderr);
    }

    [Fact]
    public async Task NoSessionAnywhere_ShowsHowToLogInForSandboxAndProduction()
    {
        CliResult test = await Ksef.RunAsync(dir.Path, "list");
        CliResult prod = await Ksef.RunAsync(dir.Path, "-e", "prod", "list");

        AssertCleanError(test);
        Assert.Contains("ksef cert new", test.Stderr);
        Assert.Contains("prawdziwa firma: ksef -e prod login --nip <NIP> --token-file <plik>", test.Stderr);
        AssertCleanError(prod);
        Assert.Contains("Brak sesji w środowisku prod (PRODUKCJA, prawdziwe faktury). Zaloguj się: ksef -e prod login", prod.Stderr);
    }

    [Theory]
    [InlineData("https://api.ksef.example.com")]
    [InlineData("http://10.0.0.5:8080")]
    [InlineData("nie-adres")]
    public async Task KsefApiUrl_OutsideThisMachine_IsRejectedBeforeAnything(string url)
    {
        FakeKsef.WriteLoginSession(dir.Path, "1234563218", "prod");

        CliResult result = await Ksef.RunAsync(dir.Path, null, new Dictionary<string, string> { ["KSEF_API_URL"] = url }, "-e", "prod", "list");

        AssertCleanError(result);
        Assert.Contains("KSEF_API_URL wskazuje poza ten komputer", result.Stderr);
    }

    [Fact]
    public async Task UnknownEnvironment_IsRejected()
    {
        CliResult result = await Ksef.RunAsync(dir.Path, "session", "-e", "prd");

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("prd", result.Stderr);
    }

    // --- błędy użycia (kod wyjścia 2) ---

    [Theory]
    [InlineData("nieznana")]
    [InlineData("--nieznana")]
    [InlineData("session", "--nieznana")]
    [InlineData("login", "--nip")]
    [InlineData("show", "-o")]
    [InlineData("cert", "new")]
    [InlineData("--env", "nieznane", "session")]
    public async Task UsageError_ReturnsExitCode2_WithoutStackTrace(params string[] args)
    {
        CliResult result = await Ksef.RunAsync(dir.Path, args);

        Assert.Equal(2, result.ExitCode);
        Assert.NotEmpty(result.Stderr);
        Assert.DoesNotContain("Unhandled exception", result.Stderr);
        Assert.DoesNotContain("   at ", result.Stderr);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("login", "--help")]
    public async Task Help_ReturnsExitCode0(params string[] args)
    {
        CliResult result = await Ksef.RunAsync(dir.Path, args);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Stderr);
        Assert.NotEmpty(result.Stdout);
    }

    private static async Task<CliResult> RunInPseudoTerminalAsync(string command)
    {
        System.Diagnostics.ProcessStartInfo start = new("script")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // util-linux: script -qec POLECENIE PLIK; macOS (BSD): script -q PLIK POLECENIE… (kod wyjścia zawsze z dziecka).
        string[] args = OperatingSystem.IsMacOS() ? ["-q", "/dev/null", "sh", "-c", command] : ["-qec", command, "/dev/null"];
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }
        using System.Diagnostics.Process process = System.Diagnostics.Process.Start(start)!;
        string stdout = await process.StandardOutput.ReadToEndAsync();
        string stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new CliResult(process.ExitCode, Encoding.UTF8.GetBytes(stdout), stderr);
    }
}
