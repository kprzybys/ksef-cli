using System.CommandLine;
using System.Runtime.Versioning;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

// Narzędzie dla Linuksa i macOS: prawa plików (0600/0700), katalog sesji ($XDG_RUNTIME_DIR, na macOS $TMPDIR).
[assembly: SupportedOSPlatform("linux")]
[assembly: SupportedOSPlatform("macos")]

namespace KsefCli;

/// <summary>
/// Wspólne zasady wejścia/wyjścia komend: `-` oznacza stdin/stdout, wynik idzie na stdout,
/// diagnostyka na stderr, `--json` daje wynik dla skryptów.
/// </summary>
public static class CliIo
{
    public const string StdStream = "-";

    private const UnixFileMode PrivateFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode GroupOrOtherPermissions =
        UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
        UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute;

    private static readonly JsonSerializerOptions JsonOptions = KsefJson.Configure(new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        // Polskie znaki wprost, nie jako \uXXXX — wynik czyta też człowiek, a jq radzi sobie z obydwoma.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    }, CliJsonContext.Default);

    public static Option<bool> JsonOption() => new("--json")
    {
        Description = "Wynik w JSON na stdout (dla skryptów)",
    };

    /// <summary>Nazwa wejścia w komunikatach: ścieżka jak podana albo `<stdin>`.</summary>
    public static string DisplayName(string path) => path == StdStream ? "<stdin>" : path;

    public static byte[] ReadAllBytes(string path)
    {
        if (path != StdStream)
        {
            return File.ReadAllBytes(path);
        }
        using Stream stdin = Console.OpenStandardInput();
        using MemoryStream buffer = new();
        stdin.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>
    /// Zapisuje gotowy wynik naraz, żeby błąd w trakcie nie zostawił połowy pliku.
    /// Dla ścieżki innej niż `-` na systemach uniksowych:
    /// (a) gdy ścieżka podana przez użytkownika (przed rozwiązaniem dowiązań) zaczyna się od `/dev/` lub `/proc/`,
    ///     zapisuje bezpośrednio do celu bez pliku tymczasowego i bez zmiany praw (np. `/dev/null`, `/dev/stdout`);
    /// (b) gdy cel już istnieje i otwarty bez obcinania ma <see cref="Stream.CanSeek"/> == false (FIFO, potok,
    ///     gniazdo, terminal), zapisuje bezpośrednio do tego strumienia;
    /// (c) w pozostałych przypadkach zapisuje atomowo przez plik tymczasowy z prawami 0600.
    /// </summary>
    public static void WriteAllBytes(string path, byte[] content)
    {
        if (path == StdStream)
        {
            using Stream stdout = Console.OpenStandardOutput();
            stdout.Write(content);
            return;
        }
        if (!OperatingSystem.IsWindows())
        {
            if (IsSpecialPath(path))
            {
                using FileStream direct = new(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                direct.Write(content);
                return;
            }
            if (File.Exists(path))
            {
                using FileStream existing = new(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
                if (!existing.CanSeek)
                {
                    existing.Write(content);
                    return;
                }
            }
        }
        WriteFileAtomically(path, content);
    }

    private static bool IsSpecialPath(string path) =>
        path.StartsWith("/dev/", StringComparison.Ordinal) || path.StartsWith("/proc/", StringComparison.Ordinal);

    /// <summary>
    /// Identyfikatory z argumentów albo — gdy brak lub `-` — ze stdin, po jednym w wierszu; z wiersza bierzemy
    /// pierwszą kolumnę TSV, więc wynik `ksef list` / `ksef send` można przekazać dalej bez `cut`.
    /// </summary>
    public static IReadOnlyList<string> ReadIdentifiers(string[] args)
    {
        if (args is not [] and not [StdStream])
        {
            return args;
        }
        List<string> identifiers = [];
        while (Console.In.ReadLine() is { } line)
        {
            string first = line.Split('\t', 2)[0].Trim();
            if (first.Length > 0)
            {
                identifiers.Add(first);
            }
        }
        return identifiers;
    }

    /// <summary>
    /// Zapis przez plik tymczasowy (na Uniksie tworzony od razu z prawami 0600) i zmianę nazwy — przerwany zapis
    /// nie zostawia uciętego pliku, a nadpisanie istniejącego też daje prawa 0600.
    /// </summary>
    public static void WriteFileAtomically(string path, byte[] content)
    {
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        FileStreamOptions options = new()
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
        };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = PrivateFileMode;
        }
        try
        {
            using (FileStream file = new(temp, options))
            {
                file.Write(content);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            throw;
        }
    }

    /// <summary>Typ wyniku musi być w <see cref="CliJsonContext"/>.</summary>
    public static void WriteJson<T>(T value) =>
        Console.Out.WriteLine(JsonSerializer.Serialize(value, (JsonTypeInfo<T>)JsonOptions.GetTypeInfo(typeof(T))));

    public static void Error(string message) => Console.Error.WriteLine($"ksef: {message}");

    public static void Warning(string message) => Console.Error.WriteLine($"ksef: ostrzeżenie: {message}");

    /// <summary>
    /// Ostrzega na stderr, gdy plik z sekretem (token, PIN) ma jakiekolwiek prawa dla grupy lub innych.
    /// Nie przerywa działania; pomija `-` (stdin) oraz Windows.
    /// </summary>
    public static void WarnIfAccessibleByOthers(string path)
    {
        if (path == StdStream || OperatingSystem.IsWindows())
        {
            return;
        }
        UnixFileMode mode;
        try
        {
            mode = File.GetUnixFileMode(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if ((mode & GroupOrOtherPermissions) != UnixFileMode.None)
        {
            string octal = Convert.ToString((int)mode & 0x1FF, 8).PadLeft(4, '0');
            Warning($"{path} ma prawa {octal} (dostępny dla grupy lub innych) — ogranicz dostęp: chmod 600 {path}");
        }
    }
}
