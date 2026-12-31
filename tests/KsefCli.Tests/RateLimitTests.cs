using System.Globalization;
using System.Text.Json;

namespace KsefCli.Tests;

/// <summary>
/// Długi limit żądań (429 z Retry-After dłuższym niż minuta) w środku serii: kolejne żądania i tak by odpadły,
/// a MF zapowiada za nie dłuższą blokadę. Komenda kończy serię i oddaje to, co już wiadomo.
/// </summary>
public class RateLimitTests
{
    private const string Nip = "5908996669";
    private const string Session = "20261030-SO-394363C000-F9191A9DA9-98";

    private static string KsefNumber(int n) => $"{Nip}-20261030-{n:X12}-00";

    private static FakeResponse LongLimit() =>
        new(429, JsonSerializer.Serialize(new { status = new { code = 429, description = "Too Many Requests", details = new[] { "Przekroczono limit 180 żądań na godzinę. Spróbuj ponownie po 3300 sekundach." } } }),
            Headers: new Dictionary<string, string> { ["Retry-After"] = "3300" });

    [Fact]
    public async Task Send_LongRateLimitMidway_StopsSendingAndKeepsAcceptedNumbers()
    {
        using FakeKsef ksef = new();
        int sent = 0;
        ksef.On("POST", "sessions/online", (_, _) => FakeResponse.Json(new { referenceNumber = Session, validUntil = DateTimeOffset.UtcNow.AddHours(12) }));
        ksef.On("POST", $"sessions/online/{Session}/invoices", (_, _) => Interlocked.Increment(ref sent) is var n && n <= 3
            ? FakeResponse.Json(new { referenceNumber = $"20261030-EE-{n:D10}-0000000000-00" })
            : LongLimit());
        ksef.On("GET", $@"sessions/{Session}/invoices/20261030-EE-(\d{{10}})-0000000000-00", (_, match) => FakeResponse.Json(new
        {
            ordinalNumber = 1,
            referenceNumber = "x",
            invoicingDate = DateTimeOffset.UtcNow,
            ksefNumber = KsefNumber(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)),
            status = new { code = 200, description = "Sukces" },
        }));
        ksef.On("POST", $"sessions/online/{Session}/close", (_, _) => new FakeResponse(204));
        using TempDir dir = new();
        string[] files = [.. Enumerable.Range(1, 10).Select(i => dir.File($"f{i}.xml"))];
        foreach (string file in files)
        {
            File.WriteAllBytes(file, TestData.InvoiceToSend(Nip));
        }
        FakeKsef.WriteLoginSession(dir.Path, Nip);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Concat(Enumerable.Range(1, 3).Select(i => $"{KsefNumber(i)}\t{files[i - 1]}\t{Session}\n")), result.Stdout);
        Assert.Equal(4, ksef.RequestsTo("POST", $"sessions/online/{Session}/invoices").Count);
        Assert.Single(ksef.RequestsTo("POST", $"sessions/online/{Session}/close"));
        Assert.Contains($"{files[3]}: HTTP 429", result.Stderr);
        Assert.Contains($"{files[9]}: nie wysłano — limit żądań KSeF", result.Stderr);
    }

    [Fact]
    public async Task Send_LongRateLimitOnStatuses_StopsAskingAndGivesReferences()
    {
        using FakeKsef ksef = new();
        int sent = 0;
        ksef.On("POST", "sessions/online", (_, _) => FakeResponse.Json(new { referenceNumber = Session, validUntil = DateTimeOffset.UtcNow.AddHours(12) }));
        ksef.On("POST", $"sessions/online/{Session}/invoices", (_, _) =>
            FakeResponse.Json(new { referenceNumber = $"20261030-EE-{Interlocked.Increment(ref sent):D10}-0000000000-00" }));
        ksef.On("GET", $@"sessions/{Session}/invoices/20261030-EE-(\d{{10}})-0000000000-00", (_, _) => LongLimit());
        ksef.On("POST", $"sessions/online/{Session}/close", (_, _) => new FakeResponse(204));
        using TempDir dir = new();
        string[] files = [.. Enumerable.Range(1, 7).Select(i => dir.File($"f{i}.xml"))];
        foreach (string file in files)
        {
            File.WriteAllBytes(file, TestData.InvoiceToSend(Nip));
        }
        FakeKsef.WriteLoginSession(dir.Path, Nip);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(ksef.RequestsTo("GET", $"sessions/{Session}/invoices/.*"));
        Assert.Single(ksef.RequestsTo("POST", $"sessions/online/{Session}/close"));
        for (int i = 1; i <= 7; i++)
        {
            Assert.Contains($"{files[i - 1]}: STATUS NIEZNANY", result.Stderr);
            Assert.Contains($"20261030-EE-{i:D10}-0000000000-00", result.Stderr);
        }
    }

    [Fact]
    public async Task Send_LongRateLimitOnSessionList_AsksOnceAndDoesNotClaimInvoiceIsMissing()
    {
        using FakeKsef ksef = new();
        ksef.On("POST", "sessions/online", (_, _) => FakeResponse.Json(new { referenceNumber = Session, validUntil = DateTimeOffset.UtcNow.AddHours(12) }));
        ksef.On("POST", $"sessions/online/{Session}/invoices", (_, _) => FakeResponse.Abort);
        ksef.On("GET", $"sessions/{Session}/invoices", (_, _) => LongLimit());
        ksef.On("POST", $"sessions/online/{Session}/close", (_, _) => new FakeResponse(204));
        using TempDir dir = new();
        string file = dir.File("f1.xml");
        File.WriteAllBytes(file, TestData.InvoiceToSend(Nip));
        FakeKsef.WriteLoginSession(dir.Path, Nip);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", file]);

        Assert.Equal(1, result.ExitCode);
        Assert.Single(ksef.RequestsTo("GET", $"sessions/{Session}/invoices"));
        Assert.Contains("nie udało się sprawdzić sesji", result.Stderr);
        Assert.DoesNotContain("nie widać w sesji", result.Stderr);
    }

    [Fact]
    public async Task Get_LongRateLimitMidway_StopsButStillListsFilesAlreadyOnDisk()
    {
        using FakeKsef ksef = new();
        int calls = 0;
        ksef.On("GET", "invoices/ksef/.*", (_, _) => Interlocked.Increment(ref calls) <= 2 ? FakeResponse.Xml("<Faktura/>") : LongLimit());
        using TempDir dir = new();
        FakeKsef.WriteLoginSession(dir.Path, Nip);
        string target = dir.File("out");
        Directory.CreateDirectory(target);
        string existing = Path.Combine(target, KsefNumber(10) + ".xml");
        File.WriteAllText(existing, "<Faktura/>");

        CliResult result = await ksef.RunAsync(dir.Path, ["get", "-d", target, .. Enumerable.Range(1, 10).Select(KsefNumber)]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(3, ksef.RequestsTo("GET", "invoices/ksef/.*").Count);
        Assert.Equal([Path.Combine(target, KsefNumber(1) + ".xml"), Path.Combine(target, KsefNumber(2) + ".xml"), existing],
            result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("nie pobrano kolejnych 6", result.Stderr);
    }

    [Fact]
    public async Task Upo_LongRateLimitMidway_Stops()
    {
        using FakeKsef ksef = new();
        int calls = 0;
        ksef.On("GET", $"sessions/{Session}/invoices/ksef/.*/upo", (_, _) => Interlocked.Increment(ref calls) <= 2 ? FakeResponse.Xml("<Potwierdzenie/>") : LongLimit());
        using TempDir dir = new();
        FakeKsef.WriteLoginSession(dir.Path, Nip);

        CliResult result = await ksef.RunAsync(dir.Path, ["upo", "--session", Session, "-d", dir.File("out"), .. Enumerable.Range(1, 10).Select(KsefNumber)]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(3, ksef.RequestsTo("GET", ".*/upo").Count);
        Assert.Equal(2, result.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("nie pobrano kolejnych 7", result.Stderr);
    }
}
