using System.Globalization;
using System.Security.Cryptography;

namespace KsefCli.Tests;

/// <summary>
/// „STATUS NIEZNANY” tylko wtedy, gdy żądanie z fakturą mogło dotrzeć do KSeF, a numer referencyjny
/// z listy sesji przypada najwyżej jednej fakturze. Do tego krótkie 429 poza samą wysyłką faktur.
/// </summary>
public class SendUncertaintyTests
{
    private const string Nip = "5908996669";
    private const string Session = "20261030-SO-394363C000-F9191A9DA9-98";
    private const string InvoicesPath = $"sessions/online/{Session}/invoices";

    private static string InvoiceReference(int n) => $"20261030-EE-{n:D10}-0000000000-00";

    private static string KsefNumber(int n) => $"{Nip}-20261030-{n:X12}-00";

    private static FakeResponse ShortLimit() => new(429, "{}", Headers: new Dictionary<string, string> { ["Retry-After"] = "1" });

    private static FakeResponse Opened() => FakeResponse.Json(new { referenceNumber = Session, validUntil = DateTimeOffset.UtcNow.AddHours(12) });

    private static FakeKsef OnlineSession(Func<int, FakeResponse?>? invoice = null)
    {
        FakeKsef ksef = new();
        int sent = 0;
        ksef.On("POST", "sessions/online", (_, _) => Opened());
        ksef.On("POST", InvoicesPath, (_, _) =>
        {
            int n = Interlocked.Increment(ref sent);
            return invoice?.Invoke(n) ?? FakeResponse.Json(new { referenceNumber = InvoiceReference(n) });
        });
        ksef.On("GET", $@"sessions/{Session}/invoices/20261030-EE-(\d{{10}})-0000000000-00", (_, match) => FakeResponse.Json(new
        {
            ordinalNumber = 1,
            referenceNumber = "x",
            invoicingDate = DateTimeOffset.UtcNow,
            ksefNumber = KsefNumber(int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)),
            status = new { code = 200, description = "Sukces" },
        }));
        ksef.On("POST", $"sessions/online/{Session}/close", (_, _) => new FakeResponse(204));
        return ksef;
    }

    /// <summary>Access token z odświeżenia zawsze zaraz wygasa, więc każde żądanie zaczyna się od kolejnego odświeżenia.</summary>
    private static void RefreshBeforeEveryRequest(FakeKsef ksef, Func<int, FakeResponse?> refresh)
    {
        int calls = 0;
        ksef.On("POST", "auth/token/refresh", (_, _) =>
        {
            int n = Interlocked.Increment(ref calls);
            return refresh(n) ?? FakeResponse.Json(new { accessToken = new { token = $"fake-access-{n}", validUntil = DateTimeOffset.UtcNow.AddSeconds(5) } });
        });
    }

    /// <summary>Pliki z tą samą treścią (ten sam skrót SHA-256).</summary>
    private static string[] Copies(TempDir dir, int count, bool accessExpired = false)
    {
        byte[] xml = TestData.InvoiceToSend(Nip);
        string[] files = [.. Enumerable.Range(1, count).Select(i => dir.File($"f{i}.xml"))];
        foreach (string file in files)
        {
            File.WriteAllBytes(file, xml);
        }
        FakeKsef.WriteLoginSession(dir.Path, Nip, accessExpired: accessExpired);
        return files;
    }

    [Theory]
    [InlineData(400)]
    [InlineData(503)]
    [InlineData(-1)]
    public async Task Send_TokenRefreshFailsBeforeInvoice_IsNotSentNotUnknown(int status)
    {
        // Odświeżenia: 1 otwarcie sesji, 2 faktura 1, 3 faktura 2 — błąd, zanim faktura 2 wyszła z komputera.
        using FakeKsef ksef = OnlineSession();
        RefreshBeforeEveryRequest(ksef, n => n != 3 ? null : status switch
        {
            -1 => FakeResponse.Abort,
            400 => FakeResponse.Error(400, 21301, "Brak autoryzacji"),
            _ => new FakeResponse(status),
        });
        using TempDir dir = new();
        string[] files = Copies(dir, 3, accessExpired: true);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"{KsefNumber(1)}\t{files[0]}\t{Session}\n", result.Stdout);
        Assert.Contains($"{files[1]}: nie wysłano", result.Stderr);
        Assert.Contains($"{files[2]}: nie wysłano", result.Stderr);
        Assert.DoesNotContain("STATUS NIEZNANY", result.Stderr);
        Assert.Single(ksef.RequestsTo("POST", InvoicesPath));
        Assert.Empty(ksef.RequestsTo("GET", $"sessions/{Session}/invoices"));
    }

    [Fact]
    public async Task Send_CircuitBreakerOpens_OnlyRequestedInvoicesAreUnknown()
    {
        // Po 5 błędach z rzędu bezpiecznik biblioteki MF odcina żądania: faktury 6 i 7 nie wyszły z komputera.
        using FakeKsef ksef = OnlineSession(invoice: _ => new FakeResponse(503));
        using TempDir dir = new();
        string[] files = Copies(dir, 7);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(5, ksef.RequestsTo("POST", InvoicesPath).Count);
        Assert.All(files[..5], file => Assert.Contains($"{file}: STATUS NIEZNANY", result.Stderr));
        Assert.All(files[5..], file => Assert.Contains($"{file}: nie wysłano", result.Stderr));
    }

    [Fact]
    public async Task Send_InterruptedWhileRefreshingToken_IsNotSentNotUnknown()
    {
        TaskCompletionSource refreshing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FakeKsef ksef = OnlineSession();
        RefreshBeforeEveryRequest(ksef, n =>
        {
            if (n == 3)
            {
                refreshing.TrySetResult();
                Thread.Sleep(TimeSpan.FromSeconds(20));
            }
            return null;
        });
        using TempDir dir = new();
        string[] files = Copies(dir, 2, accessExpired: true);

        CliResult result = await Ksef.RunInterruptedAsync(dir.Path, refreshing.Task,
            new Dictionary<string, string> { ["KSEF_API_URL"] = ksef.Url }, ["send", .. files]);

        Assert.Equal(130, result.ExitCode);
        Assert.Contains($"{files[0]}: STATUS NIEZNANY: przerwano przed numerem KSeF", result.Stderr);
        Assert.Contains($"{files[1]}: nie wysłano — przerwano", result.Stderr);
    }

    [Fact]
    public async Task Send_InterruptedWhileWaitingOutRateLimit_IsNotSentNotUnknown()
    {
        // 429 znaczy, że KSeF faktury nie przyjął; Ctrl+C przychodzi w czasie czekania na ponowienie.
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FakeKsef ksef = OnlineSession(invoice: n =>
        {
            _ = Task.Delay(TimeSpan.FromSeconds(2)).ContinueWith(_ => waiting.TrySetResult(), TaskScheduler.Default);
            return new FakeResponse(429, "{}", Headers: new Dictionary<string, string> { ["Retry-After"] = "30" });
        });
        using TempDir dir = new();
        string[] files = Copies(dir, 1);

        CliResult result = await Ksef.RunInterruptedAsync(dir.Path, waiting.Task,
            new Dictionary<string, string> { ["KSEF_API_URL"] = ksef.Url }, ["send", .. files]);

        Assert.Equal(130, result.ExitCode);
        Assert.Contains($"{files[0]}: nie wysłano — przerwano", result.Stderr);
    }

    [Fact]
    public async Task Send_InterruptedWhileWaitingForStatus_LimitedCloseDoesNotLoseResults()
    {
        // Po Ctrl+C proces ma 15 s: czekanie na zamknięcie sesji nie może zjeść wyniku wysłanych faktur.
        TaskCompletionSource polling = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FakeKsef ksef = OnlineSession();
        ksef.On("GET", $"sessions/{Session}/invoices/.+", (_, _) =>
        {
            polling.TrySetResult();
            return FakeResponse.Json(new { ordinalNumber = 1, referenceNumber = "x", invoicingDate = DateTimeOffset.UtcNow, status = new { code = 150, description = "W trakcie" } });
        });
        ksef.On("POST", $"sessions/online/{Session}/close", (_, _) => new FakeResponse(429, "{}", Headers: new Dictionary<string, string> { ["Retry-After"] = "30" }));
        using TempDir dir = new();
        string[] files = Copies(dir, 1);

        CliResult result = await Ksef.RunInterruptedAsync(dir.Path, polling.Task,
            new Dictionary<string, string> { ["KSEF_API_URL"] = ksef.Url }, ["send", .. files]);

        Assert.Equal(130, result.ExitCode);
        Assert.Contains($"{files[0]}: STATUS NIEZNANY: przerwano przed numerem KSeF", result.Stderr);
        Assert.Contains(InvoiceReference(1), result.Stderr);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public async Task Send_SameContentTwice_LostResponseGetsItsOwnReference(int first, int second)
    {
        // KSeF ma w sesji obie kopie; odpowiedź na pierwszą zginęła. Kolejność na liście nie może mieć znaczenia.
        using FakeKsef ksef = OnlineSession(invoice: n => n == 1 ? FakeResponse.Abort : null);
        using TempDir dir = new();
        string[] files = Copies(dir, 2);
        SessionList(ksef, files[0], first, second);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal($"{KsefNumber(1)}\t{files[0]}\t{Session}\n{KsefNumber(2)}\t{files[1]}\t{Session}\n", result.Stdout);
    }

    [Fact]
    public async Task Send_SameContentTwice_ReferenceOfOtherCopyIsNotReused()
    {
        // Na liście jest tylko druga kopia (z odpowiedzią): o pierwszej nic nie wiadomo.
        using FakeKsef ksef = OnlineSession(invoice: n => n == 1 ? FakeResponse.Abort : null);
        using TempDir dir = new();
        string[] files = Copies(dir, 2);
        SessionList(ksef, files[0], 2);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"{KsefNumber(2)}\t{files[1]}\t{Session}\n", result.Stdout);
        Assert.Contains($"{files[0]}: STATUS NIEZNANY", result.Stderr);
    }

    [Fact]
    public async Task Send_SameContentTwice_BothResponsesLost_OneReferenceServesOneInvoice()
    {
        using FakeKsef ksef = OnlineSession(invoice: _ => FakeResponse.Abort);
        using TempDir dir = new();
        string[] files = Copies(dir, 2);
        SessionList(ksef, files[0], 1);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"{KsefNumber(1)}\t{files[0]}\t{Session}\n", result.Stdout);
        Assert.Contains($"{files[1]}: STATUS NIEZNANY", result.Stderr);
    }

    [Fact]
    public async Task Send_ShortRateLimitAroundSession_IsWaitedOut()
    {
        using FakeKsef ksef = OnlineSession();
        LimitOnce(ksef, "GET", "security/public-key-certificates");
        LimitOnce(ksef, "POST", "sessions/online");
        LimitOnce(ksef, "POST", $"sessions/online/{Session}/close");
        RefreshBeforeEveryRequest(ksef, n => n == 1 ? ShortLimit() : null);
        using TempDir dir = new();
        string[] files = Copies(dir, 1, accessExpired: true);

        CliResult result = await ksef.RunAsync(dir.Path, ["send", .. files]);

        Assert.True(result.ExitCode == 0, result.Stderr);
        Assert.Equal($"{KsefNumber(1)}\t{files[0]}\t{Session}\n", result.Stdout);
        Assert.Empty(result.Stderr);
        Assert.Equal(2, ksef.RequestsTo("POST", $"sessions/online/{Session}/close").Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Login_ShortRateLimitAtEveryStep_IsWaitedOut(bool withToken)
    {
        using FakeKsef ksef = LoginExternalTests.AuthenticatingKsef();
        ksef.On("POST", "auth/ksef-token", (_, _) => FakeResponse.Json(new
        {
            referenceNumber = LoginExternalTests.Reference,
            authenticationToken = new { token = "fake-authentication-token", validUntil = DateTimeOffset.UtcNow.AddMinutes(15) },
        }));
        LimitOnce(ksef, "GET", "security/public-key-certificates");
        LimitOnce(ksef, "POST", "auth/challenge");
        LimitOnce(ksef, "POST", withToken ? "auth/ksef-token" : "auth/xades-signature");
        LimitOnce(ksef, "GET", $"auth/{LoginExternalTests.Reference}");
        LimitOnce(ksef, "POST", "auth/token/redeem");
        using TempDir dir = new();
        string file = dir.File("credential");
        if (withToken)
        {
            File.WriteAllText(file, "fake-ksef-token");
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        else
        {
            CliResult cert = await Ksef.RunAsync(dir.Path, "cert", "new", "--nip", Nip, "-o", file);
            Assert.True(cert.ExitCode == 0, cert.Stderr);
        }

        CliResult login = await ksef.RunAsync(dir.Path, "login", "--nip", Nip, withToken ? "--token-file" : "--cert", file);

        Assert.True(login.ExitCode == 0, login.Stderr);
        Assert.Equal(0, (await ksef.RunAsync(dir.Path, "session")).ExitCode);
        Assert.Equal(2, ksef.RequestsTo("POST", "auth/token/redeem").Count);
    }

    [Fact]
    public async Task LoginSigned_ShortRateLimit_IsWaitedOut()
    {
        using FakeKsef ksef = LoginExternalTests.AuthenticatingKsef();
        using TempDir dir = new();
        CliResult request = await ksef.RunAsync(dir.Path, "login", "--nip", Nip, "--request");
        string file = dir.File("signed.xml");
        File.WriteAllText(file, await LoginExternalTests.SignExternallyAsync(dir, Nip, request.Stdout));
        LimitOnce(ksef, "POST", "auth/xades-signature");

        CliResult login = await ksef.RunAsync(dir.Path, "login", "--nip", Nip, "--signed", file);

        Assert.True(login.ExitCode == 0, login.Stderr);
        Assert.Equal(2, ksef.RequestsTo("POST", "auth/xades-signature").Count);
    }

    private static void SessionList(FakeKsef ksef, string file, params int[] references)
    {
        string hash = Convert.ToBase64String(SHA256.HashData(File.ReadAllBytes(file)));
        ksef.On("GET", $"sessions/{Session}/invoices", (_, _) => FakeResponse.Json(new
        {
            invoices = references.Select(n => new { ordinalNumber = n, referenceNumber = InvoiceReference(n), invoiceHash = hash, invoicingDate = DateTimeOffset.UtcNow, status = new { code = 100, description = "W trakcie" } }),
        }));
    }

    /// <summary>Pierwsze żądanie dostaje 429 z Retry-After 1 s, następne — odpowiedź zwykłej trasy.</summary>
    private static void LimitOnce(FakeKsef ksef, string method, string path)
    {
        int calls = 0;
        ksef.Intercept(method, path, () => Interlocked.Increment(ref calls) == 1 ? ShortLimit() : null);
    }
}
