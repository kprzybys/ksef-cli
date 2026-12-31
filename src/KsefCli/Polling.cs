using System.Diagnostics;

namespace KsefCli;

/// <summary>
/// Przerwy między pytaniami o status: na początku krótkie (KSeF zwykle kończy w ułamku sekundy), potem rosną
/// razem z czasem oczekiwania — spóźnienie to najwyżej ok. 1/3 tego, co już czekaliśmy. Przy długim czekaniu
/// ok. 26 pytań na minutę, czyli poniżej najniższego limitu KSeF dla tych żądań (30/min przy logowaniu).
/// Jeden obiekt na całe oczekiwanie, także na serię faktur: osobny dla każdej zaczynałby od krótkich przerw.
/// </summary>
public sealed class Polling
{
    private static readonly TimeSpan Shortest = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(4);
    private readonly Stopwatch elapsed = Stopwatch.StartNew();

    public Task WaitAsync(CancellationToken cancellationToken) => Task.Delay(Next(elapsed.Elapsed), cancellationToken);

    public static TimeSpan Next(TimeSpan elapsed) =>
        elapsed / 3 is var delay && delay < Shortest ? Shortest : delay > Longest ? Longest : delay;
}
