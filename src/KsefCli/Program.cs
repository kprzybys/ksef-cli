using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using KsefCli;
using KsefCli.Commands;

// Teksty System.CommandLine (pomoc, błędy składni) zawsze po polsku, jak reszta komunikatów: bez ICU .NET nie bierze
// języka z LANG.
CultureInfo polish = CultureInfo.GetCultureInfo("pl");
CultureInfo.CurrentUICulture = polish;
CultureInfo.DefaultThreadCurrentUICulture = polish;

Option<string> envOption = new("--env", "-e")
{
    Description = $"Środowisko KSeF: test (piaskownica), demo (próba), prod (prawdziwe faktury); domyślnie z ${KsefEnvironment.EnvVariable}, a bez niej test",
    HelpName = string.Join('|', KsefEnvironment.Names),
    DefaultValueFactory = _ => KsefEnvironment.DefaultName,
    Recursive = true,
};
envOption.Validators.Add(result =>
{
    string name = result.GetValueOrDefault<string>();
    if (!KsefEnvironment.Names.Contains(name, StringComparer.Ordinal))
    {
        string source = result.Implicit ? $"{KsefEnvironment.EnvVariable}={name}" : name;
        result.AddError($"Nieznane środowisko: {source}. Dozwolone: {string.Join(", ", KsefEnvironment.Names)}.");
    }
});

RootCommand root = new("ksef — obsługa KSeF z wiersza poleceń (oficjalny klient MF)");
root.Options.Add(envOption);
root.SetAction(_ => FirstSteps.Write(Console.Out));
root.Subcommands.Add(StatusCommand.Create(envOption));
root.Subcommands.Add(ValidateCommand.Create());
root.Subcommands.Add(ShowCommand.Create(envOption));
root.Subcommands.Add(CertCommand.Create());
root.Subcommands.Add(LoginCommand.Create(envOption));
root.Subcommands.Add(SessionCommands.CreateLogout(envOption));
root.Subcommands.Add(SessionCommands.CreateList(envOption));
root.Subcommands.Add(ListCommand.Create(envOption));
root.Subcommands.Add(SendCommand.Create(envOption));
root.Subcommands.Add(GetCommand.Create(envOption));
root.Subcommands.Add(UpoCommand.Create(envOption));

// KSEF_API_URL to furtka dla symulatora KSeF w testach: tylko na ten komputer, inaczej zapomniana albo podstawiona
// zmienna wysłałaby token (także produkcyjny) i faktury na obcy serwer.
if (Environment.GetEnvironmentVariable(KsefEnvironment.ApiUrlVariable) is { Length: > 0 } apiUrl
    && !(Uri.TryCreate(apiUrl, UriKind.Absolute, out Uri? api) && api.IsLoopback))
{
    CliIo.Error($"{KsefEnvironment.ApiUrlVariable} wskazuje poza ten komputer — dozwolony tylko lokalny symulator KSeF (np. http://127.0.0.1:…). Usuń zmienną: unset {KsefEnvironment.ApiUrlVariable}");
    return 1;
}

// Własna obsługa błędów zamiast domyślnej: zrzut stosu tylko dla błędów programu (CliErrors).
// Po Ctrl+C/SIGTERM `send` potrzebuje chwili, żeby wypisać numery już wysłanych faktur i zamknąć sesje
// (domyślnie System.CommandLine kończy proces po 2 s).
InvocationConfiguration invocation = new() { EnableDefaultExceptionHandler = false, ProcessTerminationTimeout = TimeSpan.FromSeconds(15) };
ParseResult parseResult = root.Parse(args);
try
{
    int exitCode = await parseResult.InvokeAsync(invocation);
    // Konwencja CLI: błąd użycia/składni zgłaszany przez System.CommandLine kończy się kodem 2, błąd wykonania — 1.
    return parseResult.Action is ParseErrorAction ? 2 : exitCode;
}
catch (Exception ex) when (CliErrors.Describe(ex) is { } message)
{
    CliIo.Error(message);
    return 1;
}
catch (Exception ex) when (CliErrors.IsInterrupt(ex))
{
    return 130;
}
