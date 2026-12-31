namespace Javbuddy.Screenshots;

internal sealed record DemoStudio(string Prefix, string Name, float Hue);

internal sealed record DemoActor(string FirstName, string LastName, string Kanji, string Kana, int BirthYear, int HeightCm, string Cup, int Bust, int Waist, int Hips,
    bool HasMetadata = true, bool IsFavorite = false, bool IsRetired = false)
{
    /// <summary>The app's own order.</summary>
    public string Name => $"{LastName} {FirstName}";
}

internal sealed record DemoMovie(string Code, DemoStudio Studio, string Title, DateTime Released, DateTime Added, int Minutes, IReadOnlyList<DemoActor> Cast,
    IReadOnlyList<string> Genres, int Width, int Height, string Codec, long Size)
{
    public bool IsVr => Width == 2 * Height;
    public int Seconds => Minutes * 60;
}

/// <summary>The made-up library: the same movies, people and numbers on every run, with dates counted back from today. Nothing
/// in it may come from a real library.</summary>
internal static class DemoData
{
    /// <summary>The movie with every kind of clip, whose page most of the clip pictures show.</summary>
    public const string Featured = "VLVO-176";
    public const string SceneRemoval = "NRTL-167";
    public const string Vr = "NRTL-176";
    public const string NfoConflict = "PCRN-176";

    public static readonly DateTime Today = DateTime.UtcNow.Date;

    /// <summary>The last year that is over, so its recap is whole whenever the pictures are taken.</summary>
    public static readonly int RecapYear = Today.Year - 1;

    public static readonly DemoStudio Velvet = new("VLVO", "Velvet Orbit", 14);
    public static readonly DemoStudio Paper = new("PCRN", "Paper Crane", 318);
    public static readonly DemoStudio North = new("NRTL", "Northlight", 238);
    public static readonly DemoStudio Harbor = new("HRBP", "Harbor Pictures", 184);
    public static readonly DemoStudio Lumen = new("LUMW", "Lumen Works", 84);
    public static readonly IReadOnlyList<DemoStudio> Studios = [Velvet, Paper, North, Harbor, Lumen];

    public static readonly DemoActor Sora = new("Sora", "Kisaragi", "如月 そら", "きさらぎ そら", 1997, 158, "D", 86, 58, 85, IsFavorite: true);
    public static readonly DemoActor Hana = new("Hana", "Mizuno", "水野 はな", "みずの はな", 1996, 164, "C", 84, 59, 86, IsFavorite: true);
    public static readonly DemoActor Riko = new("Riko", "Tsukishima", "月島 りこ", "つきしま りこ", 1992, 167, "D", 88, 60, 88, IsRetired: true);
    public static readonly DemoActor Ayame = new("Ayame", "Kuroda", "黒田 あやめ", "くろだ あやめ", 1990, 170, "B", 82, 60, 87, IsRetired: true);
    public static readonly DemoActor Rin = new("Rin", "Takahara", "高原 りん", "たかはら りん", 1999, 155, "B", 80, 56, 82);
    public static readonly IReadOnlyList<DemoActor> Actors =
    [
        Sora, Hana, Riko, Ayame, Rin,
        new("Mio", "Amane", "天音 みお", "あまね みお", 1998, 161, "C", 83, 58, 84),
        new("Nao", "Fujisaki", "藤崎 なお", "ふじさき なお", 1994, 163, "E", 90, 60, 89),
        new("Emi", "Hoshino", "", "", 0, 0, "", 0, 0, 0, HasMetadata: false),
        new("Kana", "Shirogane", "", "", 0, 0, "", 0, 0, 0, HasMetadata: false),
        new("Yui", "Aizawa", "", "", 0, 0, "", 0, 0, 0, HasMetadata: false),
    ];

    public static readonly IReadOnlyList<string> Genres = ["Drama", "Romance", "Office", "Travel", "Comedy", "Mystery", "Cosplay", "Outdoor"];

    /// <summary>The genres that show up as newly discovered tags.</summary>
    public static readonly IReadOnlyList<string> GenresToReview = ["Mystery", "Outdoor"];

    private static readonly string[] Adjectives = ["Quiet", "Last", "Paper", "Winter", "Golden", "Hidden", "Second", "Distant", "Silver", "Borrowed", "Midnight", "Open"];
    private static readonly string[] Nouns = ["Ferry", "Lantern", "Station", "Garden", "Letter", "Harbor", "Season", "Window", "Promise", "Melody", "Road", "Library", "Umbrella"];

    /// <summary>12 and 13 have no common factor, so no two of the first 156 are the same.</summary>
    private static string Title(int index) => $"{Adjectives[index % Adjectives.Length]} {Nouns[index % Nouns.Length]}";

    private const int PerStudio = 24;

    /// <summary>The movies with a file, the one added last first.</summary>
    public static readonly IReadOnlyList<DemoMovie> Owned = [.. Enumerable.Range(0, PerStudio * Studios.Count).Select(BuildOwned)];

    /// <summary>The wanted movies, the latest release first; the first few aren't out yet.</summary>
    public static readonly IReadOnlyList<DemoMovie> Wanted = [.. Enumerable.Range(0, 18).Select(BuildWanted)];

    /// <summary>Releases that aren't in the library, for the r18.dev catalog.</summary>
    public static readonly IReadOnlyList<DemoMovie> Untracked = [.. Enumerable.Range(0, 24).Select(i => Release(i, Studios[i % Studios.Count], 400 + 3 * i, 130 + i, -(20 + 41 * i)))];

    /// <summary>What the last scan of the studio sites found.</summary>
    public static readonly IReadOnlyList<DemoMovie> Discovered =
        [.. Enumerable.Range(0, 14).Select(i => Release(i + 3, new[] { Paper, Harbor, Velvet }[i % 3], 500 + 3 * i, 140 + i, 44 - 7 * i))];

    public static DemoMovie Movie(string code) => Owned.Concat(Wanted).First(m => m.Code == code);

    private static DemoMovie BuildOwned(int index)
    {
        var random = new Random(1000 + index);
        var studio = Studios[index % Studios.Count];
        var code = $"{studio.Prefix}-{107 + 3 * (PerStudio - 1 - index / Studios.Count)}";
        var added = Today.AddDays(-(4 + index * 10.5)).AddHours(random.Next(8, 22)).AddMinutes(random.Next(60));
        var minutes = code == Featured || code == SceneRemoval ? 118 : random.Next(88, 160);
        var (width, height, codec) = code == Vr || index % 17 == 9 ? (7680, 3840, "HEVC")
            : code == Featured || code == SceneRemoval ? (1920, 1080, "AVC")
            : (index % 10) switch { 1 or 5 or 8 => (3840, 2160, "HEVC"), 3 => (1280, 720, "AVC"), 6 => (1920, 1080, "HEVC"), _ => (1920, 1080, "AVC") };
        var mbps = width switch { 7680 => 24d, 3840 => 13d, 1920 => codec == "HEVC" ? 4d : 6.2, _ => 3.1 } * (0.85 + random.NextDouble() * 0.3);

        IReadOnlyList<DemoActor> cast = code == Featured ? [Sora, Hana]
            : code == SceneRemoval ? [Hana, Sora, Riko]
            : index % 16 == 4 ? [Sora, Pick(random, 2, Actors.Count)]
            : index % 11 == 7 ? [Hana, Pick(random, 2, 7), Pick(random, 7, Actors.Count)]
            : [Actors[2 + (index * 5 + index / 7) % (Actors.Count - 2)]];
        return new DemoMovie(code, studio, Title(index), added.Date.AddDays(-random.Next(12, 420)), added, minutes, cast, PickGenres(random, code == Featured ? ["Drama", "Mystery", "Office"] : null),
            width, height, codec, (long)(minutes * 60 * mbps * 1_000_000 / 8));
    }

    private static DemoMovie BuildWanted(int index)
    {
        var studio = index % 3 == 2 ? Studios[index / 3 % 4] : Lumen;
        return Release(index, studio, 182 + 3 * (17 - index), 121 + index, 40 - 11 * index) with { Added = Today.AddDays(-(2 + 19 * index)) };
    }

    private static DemoMovie Release(int index, DemoStudio studio, int number, int title, int daysFromToday)
    {
        var random = new Random(5000 + number);
        var released = Today.AddDays(daysFromToday);
        return new DemoMovie($"{studio.Prefix}-{number}", studio, Title(title), released, released, random.Next(95, 150),
            index % 4 == 3 ? [Pick(random, 0, 7), Pick(random, 7, Actors.Count)] : [index % 2 == 0 ? Hana : Pick(random, 0, Actors.Count)], PickGenres(random, null), 1920, 1080, "AVC", 5_800_000_000);
    }

    private static DemoActor Pick(Random random, int from, int to) => Actors[random.Next(from, to)];

    private static IReadOnlyList<string> PickGenres(Random random, IReadOnlyList<string>? given) =>
        given ?? [.. Genres.OrderBy(_ => random.Next()).Take(random.Next(2, 4)).Order(StringComparer.Ordinal)];
}
