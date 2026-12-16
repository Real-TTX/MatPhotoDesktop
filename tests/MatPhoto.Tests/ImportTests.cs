using System.Security.Cryptography;
using MatPhoto.Core.Business;
using MatPhoto.Core.Files;
using MatPhoto.Core.Infrastructure;
using MatPhoto.Core.Models;
using MatPhoto.Core.Sources;

namespace MatPhoto.Tests;

/// <summary>
/// The import as MatPhoto's: duplicates by their content (a hash the index keeps lazily and a scan forgets when the file changes), albums by time and place named
/// after the town, a folder a person named as one album, screenshots per month, files without a date apart; into an album the library has or a new one at a
/// place of the person's choice; moving empties the card; the history of this computer; a MatPhoto library with the sidecar and its own duplicate check.
/// </summary>
public sealed class ImportTests : IDisposable
{
    private static readonly (double Lat, double Lon) Hamburg = (53.55, 10.0);
    private static readonly (double Lat, double Lon) Berlin = (52.52, 13.40);
    private static readonly (double Lat, double Lon) Bremen = (53.08, 8.80);

    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [Fact]
    public void The_content_hash_is_the_rule_of_matphoto_whole_photos_and_the_ends_of_a_large_video()
    {
        var photo = Path.Combine(_data.Folder, "IMG_1.JPG");
        var bytes = RandomNumberGenerator.GetBytes(300_000);
        File.WriteAllBytes(photo, bytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), ContentHash.Of(photo, MediaKind.Photo));

        // a video up to 64 MB whole; a larger one by its size, its first and its last 4 MB (MatPhoto's MediaIndexer)
        var video = Path.Combine(_data.Folder, "MOV_1.MP4");
        var size = ContentHash.FullVideoBytes + 1_000_000;
        using (var stream = File.Create(video))
        {
            stream.SetLength(size);
            stream.Write(RandomNumberGenerator.GetBytes(ContentHash.SampleBytes));
            stream.Seek(size - ContentHash.SampleBytes, SeekOrigin.Begin);
            stream.Write(RandomNumberGenerator.GetBytes(ContentHash.SampleBytes));
        }

        var all = File.ReadAllBytes(video);
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        expected.AppendData(BitConverter.GetBytes(size));
        expected.AppendData(all, 0, ContentHash.SampleBytes);
        expected.AppendData(all, (int)(size - ContentHash.SampleBytes), ContentHash.SampleBytes);
        Assert.Equal(Convert.ToHexStringLower(expected.GetHashAndReset()), ContentHash.Of(video, MediaKind.Video));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(all)), ContentHash.Of(video, MediaKind.Photo));
    }

    [Fact]
    public void Towns_are_found_offline_within_60_km_and_named_in_the_language_of_the_program()
    {
        Assert.Equal("Hamburg", GeoPlaces.Nearest(Hamburg.Lat, Hamburg.Lon)!.City);
        Assert.Equal("Lisbon", GeoPlaces.Nearest(38.71, -9.14)!.City);
        Assert.Equal("Bad Harzburg", GeoPlaces.Nearest(51.8, 10.6)!.City);
        Assert.Null(GeoPlaces.Nearest(55.5, 4.0)); // the North Sea
        Assert.Null(GeoPlaces.Nearest(0, 0));
        Assert.True(GeoPlaces.TownCount > 30000);

        // what the index keeps is GeoNames' name; a German program shows the German one, a town without one keeps its name
        var munich = GeoPlaces.Nearest(48.14, 11.58)!;
        var bussolengo = GeoPlaces.Nearest(45.469, 10.854)!;
        Assert.Equal(("Munich", "Bavaria", "DE", "Germany"), (munich.City, munich.Region, munich.CountryCode, munich.Country));
        Assert.Equal(("München", "Bayern", "Deutschland"), (GeoPlaces.TownName(munich), GeoPlaces.RegionName(munich), GeoPlaces.CountryName("DE")));
        Assert.Equal(("München", "Lissabon", "Hamburg"), (GeoPlaces.TownName("DE", "Munich"), GeoPlaces.TownName("PT", "Lisbon"), GeoPlaces.TownName("DE", "Hamburg")));
        Assert.Equal(("München, Bayern, Deutschland", "Hamburg, Deutschland", "Lissabon, Portugal"),
            (GeoPlaces.PlaceName(munich), GeoPlaces.PlaceName(GeoPlaces.Nearest(Hamburg.Lat, Hamburg.Lon)!), GeoPlaces.PlaceName(GeoPlaces.Nearest(38.71, -9.14)!)));
        Assert.Equal(("Bussolengo", "Venetien", "Italien"), (GeoPlaces.TownName(bussolengo), GeoPlaces.RegionName(bussolengo), GeoPlaces.CountryName("IT")));
        Assert.Equal(("Vereinigte Staaten", "Portugal", "Vereinigtes Königreich"), (GeoPlaces.CountryName("US"), GeoPlaces.CountryName("PT"), GeoPlaces.CountryName("GB")));
        Assert.Equal(("Unbekannt", "Bussolengo"), (GeoPlaces.TownName("DE", "Unbekannt"), GeoPlaces.TownName("IT", "Bussolengo"))); // a town the data does not know: as it is
        Assert.Equal(("Pavlovsk", "Pawlowsk"), (GeoPlaces.TownName("RU", "Pavlovsk"), GeoPlaces.TownName(GeoPlaces.Nearest(59.6833, 30.4347)!))); // two towns of that name, one with a German name: the key does not tell which, the position does
        Assert.Equal("QQ", GeoPlaces.CountryName("QQ"));

        // an English program shows the names as they are
        using (GermanTexts.English())
        {
            Assert.Equal(("Munich", "Bavaria", "Germany"), (GeoPlaces.TownName(munich), GeoPlaces.RegionName(munich), GeoPlaces.CountryName("DE")));
            Assert.Equal(("Munich", "Lisbon"), (GeoPlaces.TownName("DE", "Munich"), GeoPlaces.TownName("PT", "Lisbon")));
            Assert.Equal(("Munich, Bavaria, Germany", "Bussolengo, Veneto, Italy"), (GeoPlaces.PlaceName(munich), GeoPlaces.PlaceName(bussolengo)));
            Assert.Equal(("United States", "United Kingdom"), (GeoPlaces.CountryName("US"), GeoPlaces.CountryName("GB")));
        }

        Assert.Equal("München", GeoPlaces.TownName(munich));
    }

    [Fact]
    public void The_data_keeps_its_towns_and_shows_the_german_name_of_today()
    {
        // the towns stay those of before (a newer dump of GeoNames dropped them): a photo in Zell am See is in Saalfelden, Austria – not in Bad Reichenhall, Germany
        Assert.Equal(("Saalfelden am Steinernen Meer", "AT"), (GeoPlaces.Nearest(47.33, 12.79)!.City, GeoPlaces.Nearest(47.33, 12.79)!.CountryCode));
        Assert.Equal("Bludenz", GeoPlaces.Nearest(47.1548, 9.8225)!.City);
        var vitebsk = GeoPlaces.Nearest(55.19, 30.20)!;
        Assert.Equal(("Vitebsk", "Wizebsk"), (vitebsk.City, GeoPlaces.TownName(vitebsk))); // kept as it was, though GeoNames spells it "Viciebsk" now

        // of the German names GeoNames does not rank, the one of today: never an older exonym (Nordkastilien, Lakedaimon, Gran, Gdingen, Königgrätz, Reichenberg,
        // Neudorf) or a word translated (Goleta: "Schoner", Jūrmala: "Riga-Strand")
        string Shown(double latitude, double longitude) => GeoPlaces.PlaceName(GeoPlaces.Nearest(latitude, longitude)!);
        Assert.Equal("Toledo, Kastilien-La Mancha, Spanien", Shown(39.8581, -4.0226));
        Assert.Equal("Valladolid, Kastilien und León, Spanien", Shown(41.6554, -4.7235));
        Assert.Equal(("Sparta", "Goleta", "Esztergom", "Gdynia"), (GeoPlaces.TownName(GeoPlaces.Nearest(37.0745, 22.4301)!), GeoPlaces.TownName(GeoPlaces.Nearest(34.4358, -119.8276)!),
            GeoPlaces.TownName(GeoPlaces.Nearest(47.7928, 18.7415)!), GeoPlaces.TownName(GeoPlaces.Nearest(54.5189, 18.5319)!)));
        Assert.Equal(("Hradec Králové", "Liberec", "Jūrmala", "Spišská Nová Ves"), (GeoPlaces.TownName(GeoPlaces.Nearest(50.2092, 15.8328)!), GeoPlaces.TownName(GeoPlaces.Nearest(50.7671, 15.0562)!),
            GeoPlaces.TownName(GeoPlaces.Nearest(56.9680, 23.7704)!), GeoPlaces.TownName(GeoPlaces.Nearest(48.9446, 20.5615)!)));
    }

    [Fact]
    public void A_german_name_is_no_word_of_an_administration()
    {
        // the kept name with the word of its administration before or after it is the kept name (tools/geonames.js, germanOf)
        Assert.Equal("Rødovre", Town(55.6806, 12.4537, "Rødovre")); // not "Rødovre Kommune"
        Assert.Equal("Iloilo", Town(10.6969, 122.5644, "Iloilo")); // not "Iloilo City"
        Assert.Equal("Macerata", Town(43.2979, 13.4529, "Macerata")); // not "Provinz Macerata"
        Assert.Equal("Ibiza", Town(38.9088, 1.4330, "Ibiza")); // not "Ibiza-Stadt"
        Assert.Equal("East Brunswick", Town(40.4279, -74.4160, "East Brunswick")); // not "East Brunswick Township"
        Assert.Equal("Mexiko-Stadt", Town(19.4285, -99.1277, "Mexico City")); // a German name of its own

        // a region by its plain name, none where that is the kept one; the word kept where another region of the country has that plain name
        Assert.Equal("Wien", Region(48.2085, 16.3721, "Vienna")); // not "Bundesland Wien"
        Assert.Equal("Lissabon", Region(38.71, -9.14, "Lisbon")); // not "Distrikt Lissabon"
        Assert.Equal("Berlin", Region(52.5244, 13.4105, "State of Berlin")); // not "Land Berlin"
        Assert.Equal("Aichi", Region(35.1667, 136.7167, "Aichi")); // not "Präfektur Aichi"
        Assert.Equal("Antioquia", Region(7.4897, -74.8692, "Antioquia")); // not "Departamento de Antioquia"
        Assert.Equal("Thimphu", Region(27.4661, 89.6419, "Thimphu District")); // not "Thimphu-Distrikt"
        Assert.Equal("Machakos", Region(-1.3525, 37.4548, "Machakos County")); // not "Machakos District"
        Assert.Equal("Nghệ An Province", Region(18.6667, 105.6667, "Nghệ An Province")); // a region of Vietnam: as kept, not "Nghe An"
        Assert.Equal("Karlsbader Region", Region(50.1813, 12.6401, "Carlsbad Region")); // a word that says which before it
        Assert.Equal("Oblast Kiew", Region(50.2754, 31.7634, "Kyiv Oblast"));
        Assert.Equal("Stadt Kiew", Region(50.4547, 30.5238, "Kyiv City"));
        Assert.Equal("Oblast Moskau", Region(55.7340, 36.8592, "Moscow Oblast")); // beside the city Moscow, "Moskau"
        using (GermanTexts.English())
        {
            Assert.Equal(("Vienna", "Kyiv Oblast"), (Region(48.2085, 16.3721, "Vienna"), Region(50.2754, 31.7634, "Kyiv Oblast")));
        }
    }

    [Fact]
    public void A_german_name_is_no_ancient_name_and_no_other_place()
    {
        // tools/geonames-de-fixes.tsv: what GeoNames lists as German but is the ancient city, the town a place is a part of or one beside it
        Assert.Equal("Akhisar", Town(38.9185, 27.8401, "Akhisar")); // not "Thyatira"
        Assert.Equal("Aydın", Town(37.8450, 27.8396, "Aydın")); // not "Tralleis"
        Assert.Equal("Xincheng", Town(41.7150, 82.9325, "Xincheng")); // not "Kuqa"
        Assert.Equal("Qingnian", Town(36.8409, 115.7109, "Qingnian")); // not "Linqing"
        Assert.Equal("Gubin", Town(51.9496, 14.7284, "Gubin")); // not "Guben", the German town across the Neisse
        Assert.Equal("Siwa", Town(29.2032, 25.5196, "Sīwah")); // not "Oase Siwa"
    }

    [Fact]
    public void A_german_name_is_no_other_punctuation_of_the_kept_name()
    {
        // tools/geonames.js, rule 1: apostrophes, a hyphen or a space, "St." or "Saint" say the kept name; "Sankt" is German
        Assert.Equal("Saint-Louis", Town(47.5921, 7.5592, "Saint-Louis")); // not "St. Louis"
        Assert.Equal("King's Lynn", Town(52.7517, 0.3952, "King's Lynn")); // not "King’s Lynn"
        Assert.Equal("Lee's Summit", Town(38.9108, -94.3822, "Lee's Summit")); // not "Lee’s Summit"
        Assert.Equal("Sharm el-Sheikh", Town(27.9158, 34.3299, "Sharm el-Sheikh")); // not "Sharm el Sheikh"
        Assert.Equal("Montecatini-Terme", Town(43.8815, 10.7723, "Montecatini-Terme")); // not "Montecatini Terme"
        Assert.Equal("Sankt Petersburg", Town(59.9386, 30.3141, "Saint Petersburg"));
        Assert.Equal("St. Pölten", Town(48.2076, 15.6372, "Sankt Pölten"));
        Assert.Equal("St. Gallen", Region(47.4615, 9.0455, "Saint Gallen")); // the canton's name (a fix)
    }

    [Fact]
    public void A_german_name_is_not_the_kept_name_with_more_words()
    {
        // rule 2: a German name that holds the kept name and more is none; a shorter one the kept name holds stays
        Assert.Equal("Sutton Coldfield", Town(52.5667, -1.8167, "Sutton Coldfield")); // not "Royal Sutton Coldfield"
        Assert.Equal("Uccle", Town(50.8023, 4.3394, "Uccle")); // not "Uccle/Ukkel"
        Assert.Equal("Wil", Town(47.4615, 9.0455, "Wil")); // not "Wil SG"
        Assert.Equal("Montreuil", Town(48.8642, 2.4432, "Montreuil")); // not "Montreuil-sous-Bois"
        Assert.Equal("Palma", Town(39.5694, 2.6502, "Palma")); // not "Palma de Mallorca"
        Assert.Equal("Mestre", Town(45.4917, 12.2454, "Mestre")); // not "Mestre bei Venedig"
        Assert.Equal("Kushiro", Town(42.9750, 144.3747, "Kushiro")); // not "Kushiro-shi"
        Assert.Equal("Hamburg", Region(53.5507, 9.9930, "Hamburg")); // not "Freie und Hansestadt Hamburg"
        Assert.Equal("Biel", Town(47.1371, 7.2461, "Biel/Bienne"));
        Assert.Equal("Vitoria", Town(42.8500, -2.6727, "Gasteiz / Vitoria"));
    }

    [Fact]
    public void A_german_name_adds_no_letters_but_german_ones()
    {
        // rule 3: a German name that differs only in the marks of its letters stays where they are ä ö ü ß
        Assert.Equal("Osaka", Town(34.6938, 135.5011, "Osaka")); // not "Ōsaka"
        Assert.Equal("Kyoto", Town(35.0211, 135.7538, "Kyoto")); // not "Kyōto"
        Assert.Equal("Kyoto", Region(35.0211, 135.7538, "Kyoto"));
        Assert.Equal("Cadiz", Town(36.5267, -6.2891, "Cadiz")); // not "Cádiz"
        Assert.Equal("Lankaran", Town(38.7543, 48.8506, "Lankaran")); // not "Lənkəran"
        Assert.Equal("Ciriè", Town(45.2349, 7.6013, "Ciriè")); // not "Cirié"
        Assert.Equal("Chisinau", Town(47.0090, 28.8594, "Chisinau")); // not "Chișinău"
        Assert.Equal("Brügge", Town(51.2089, 3.2242, "Brugge"));
        Assert.Equal("Namür", Town(50.4669, 4.8675, "Namur"));
        Assert.Equal("Meißen", Town(51.1616, 13.4737, "Meissen"));
    }

    [Fact]
    public void The_towns_of_a_country_german_does_not_rename_keep_their_names()
    {
        // rule 4: US, GB, IN, VN, MX, CA, AU, NZ, IE – their towns and regions as kept but for the real German names of the fixes
        Assert.Equal("Meerut", Town(28.9800, 77.7064, "Meerut")); // not "Merath"
        Assert.Equal("Hoi An", Town(15.8794, 108.3350, "Hoi An")); // not "Hội An"
        Assert.Equal("Kaneohe", Town(21.3999, -157.7989, "Kaneohe")); // not "Kāne‘ohe"
        Assert.Equal("Taxco de Alarcón", Town(18.5571, -99.6051, "Taxco de Alarcón")); // not "Taxco"
        Assert.Equal("Acapulco", Town(16.8494, -99.9089, "Acapulco de Juárez")); // the short name German uses, a fix
        Assert.Equal("Kalgoorlie", Town(-30.7461, 121.4742, "Kalgoorlie")); // not "Kalgoorlie-Boulder"
        Assert.Equal("Waikato Region", Region(-37.7833, 175.2833, "Waikato Region")); // not "Waikato"
        Assert.Equal("Neu-Delhi", Town(28.6214, 77.2148, "New Delhi"));
        Assert.Equal("Mexiko-Stadt", Town(19.4285, -99.1277, "Mexico City"));
        Assert.Equal("Ho-Chi-Minh-Stadt", Town(10.8230, 106.6296, "Ho Chi Minh City"));
        Assert.Equal("Kalifornien", Region(34.0522, -118.2437, "California"));
        Assert.Equal("Schottland", Region(55.9521, -3.1965, "Scotland"));
        Assert.Equal("Neufundland und Labrador", Region(47.5649, -52.7093, "Newfoundland and Labrador")); // not the island, "Neufundland"
    }

    [Fact]
    public void A_doubtful_german_name_is_fixed()
    {
        // rule 5, tools/geonames-de-fixes.tsv: the name of a German camp or of a time before 1946, a transcription nobody uses, an English region
        Assert.Equal("Oświęcim", Town(50.0344, 19.2104, "Oświęcim")); // never "Auschwitz" for the town
        Assert.Equal("Baltiysk", Town(54.6546, 19.9093, "Baltiysk")); // not "Pillau"
        Assert.Equal("Zelenogradsk", Town(54.9589, 20.4767, "Zelenogradsk")); // not "Cranz"
        Assert.Equal("Lüshun", Town(38.8000, 121.2667, "Lüshun")); // not "Lüshunkou"
        Assert.Equal("Samarkand", Town(39.6546, 66.9644, "Samarkand")); // not "Samarqand"
        Assert.Equal("Bengasi", Town(32.1149, 20.0686, "Benghazi")); // not "Banghazi"
        Assert.Equal("Homyel’ Voblasc’", Region(52.4345, 30.9754, "Homyel’ Voblasc’")); // not "Gomel Oblast"
        Assert.Equal("Nairobi County", Region(-1.2833, 36.8167, "Nairobi County")); // not "Nairobi City County"
        Assert.Equal("Zhetysu Region", Region(45.0156, 78.3739, "Zhetysu Region")); // not "Jetisu Region"
        Assert.Equal("Zentraljava", Region(-6.9931, 110.4208, "Central Java")); // not "Jawa Tengah"
        Assert.DoesNotContain("PL/Oświęcim", GeoPlaces.TownsNamed("Auschwitz"));
    }

    [Theory]
    [InlineData("DE", "Munich", "München")]
    [InlineData("IT", "Milan", "Mailand")]
    [InlineData("IT", "Rome", "Rom")]
    [InlineData("BE", "Liège", "Lüttich")]
    [InlineData("BE", "Brugge", "Brügge")]
    [InlineData("CH", "Geneva", "Genf")]
    [InlineData("CH", "Neuchâtel", "Neuenburg")]
    [InlineData("CH", "Sierre", "Siders")]
    [InlineData("FR", "Strasbourg", "Straßburg")]
    [InlineData("FR", "Nice", "Nizza")]
    [InlineData("IR", "Tehran", "Teheran")]
    [InlineData("IR", "Tabriz", "Täbris")]
    [InlineData("JP", "Tokyo", "Tokio")]
    [InlineData("EG", "Cairo", "Kairo")]
    [InlineData("IQ", "Baghdad", "Bagdad")]
    [InlineData("RU", "Yaroslavl", "Jaroslawl")]
    [InlineData("UA", "Zhytomyr", "Schytomyr")]
    [InlineData("IL", "Petaẖ Tiqva", "Petach Tikwa")]
    [InlineData("RU", "Saint Petersburg", "Sankt Petersburg")]
    [InlineData("MX", "Mexico City", "Mexiko-Stadt")]
    [InlineData("IN", "New Delhi", "Neu-Delhi")]
    [InlineData("VN", "Ho Chi Minh City", "Ho-Chi-Minh-Stadt")]
    [InlineData("AM", "Vagharshapat", "Etschmiadsin")]
    [InlineData("SY", "Tadmur", "Palmyra")]
    [InlineData("TR", "Gelibolu", "Gallipoli")]
    public void A_german_name_german_really_says_stays(string code, string kept, string german)
    {
        Assert.Equal(german, GeoPlaces.TownName(code, kept));
    }

    /// <summary>The town at a position as the program names it, once the name the index keeps of it is the one given.</summary>
    private static string Town(double latitude, double longitude, string kept)
    {
        var place = GeoPlaces.Nearest(latitude, longitude)!;
        Assert.Equal(kept, place.City);
        return GeoPlaces.TownName(place);
    }

    /// <summary>The region of the town at a position as the program names it, once the name the index keeps of it is the one given.</summary>
    private static string? Region(double latitude, double longitude, string kept)
    {
        var place = GeoPlaces.Nearest(latitude, longitude)!;
        Assert.Equal(kept, place.Region);
        return GeoPlaces.RegionName(place);
    }

    [Fact]
    public void The_search_finds_a_town_and_a_country_by_both_names()
    {
        Assert.Contains("DE/Munich", GeoPlaces.TownsNamed("München"));
        Assert.Contains("DE/Munich", GeoPlaces.TownsNamed("munchen")); // case and accents ignored
        Assert.Contains("DE/Munich", GeoPlaces.TownsNamed("Munich"));
        Assert.Contains("PT/Lisbon", GeoPlaces.TownsNamed("Lissab"));
        Assert.Contains("DE/Köln", GeoPlaces.TownsNamed("koln"));
        Assert.Contains("IT/Bussolengo", GeoPlaces.TownsNamed("Bussolengo"));
        Assert.DoesNotContain("DE/München", GeoPlaces.TownsNamed("München")); // the names the index keeps, with their country

        // a German name stands for the towns that have it, not for every town of GeoNames' name: Neapel is Naples in Italy, Naples in Florida has none
        Assert.Contains("IT/Naples", GeoPlaces.TownsNamed("Neapel"));
        Assert.DoesNotContain("US/Naples", GeoPlaces.TownsNamed("Neapel"));
        Assert.Contains("US/Naples", GeoPlaces.TownsNamed("Naples"));
        Assert.DoesNotContain("US/Vienna", GeoPlaces.TownsNamed("Wien"));
        Assert.Empty(GeoPlaces.TownsNamed(" "));
        Assert.Equal(["DE"], GeoPlaces.CountriesNamed("Deutschland"));
        Assert.Equal(["DE"], GeoPlaces.CountriesNamed("germany"));
        Assert.Contains("AT", GeoPlaces.CountriesNamed("Österreich"));
        Assert.Contains("AT", GeoPlaces.CountriesNamed("Austria"));
        Assert.Empty(GeoPlaces.CountriesNamed(""));
    }

    [Fact]
    public void Photos_close_in_time_and_place_are_one_album_named_after_the_town()
    {
        var groups = ImportService.Suggest(
        [
            // a day in Hamburg, the next day too: more than 8 hours on another day is a new album
            Item(new DateTime(2025, 6, 1, 10, 0, 0), Hamburg, "Hamburg"),
            Item(new DateTime(2025, 6, 1, 18, 0, 0), Hamburg, "Hamburg"),
            Item(new DateTime(2025, 6, 2, 9, 0, 0), Hamburg, "Hamburg"),

            // the same day 280 km away, two hours later: a new album; a drive within the hour stays one
            Item(new DateTime(2025, 6, 2, 11, 0, 0), Berlin, "Berlin"),
            Item(new DateTime(2025, 6, 2, 11, 30, 0), Hamburg, "Hamburg"),

            // a party over midnight: two hours apart on two days is one album; no place: only the date
            Item(new DateTime(2025, 6, 20, 23, 0, 0)),
            Item(new DateTime(2025, 6, 21, 1, 0, 0)),

            // 95 km in two hours: further than 50 km is a new album
            Item(new DateTime(2025, 7, 1, 9, 0, 0), Hamburg, "Hamburg"),
            Item(new DateTime(2025, 7, 1, 11, 0, 0), Bremen, "Bremen"),
        ], []);

        Assert.Equal(
            [
                ("2025-06-01", "Hamburg", ImportReason.Place, 2),
                ("2025-06-02", "Hamburg", ImportReason.Place, 1),
                ("2025-06-02", "Berlin", ImportReason.Place, 2),
                ("2025-06-20", "", ImportReason.Time, 2),
                ("2025-07-01", "Hamburg", ImportReason.Place, 1),
                ("2025-07-01", "Bremen", ImportReason.Place, 1),
            ],
            groups.Select(group => (group.Date!.Value.ToString("yyyy-MM-dd"), group.Title, group.Reason, group.Items.Count)));
        Assert.Equal(["Berlin", "Hamburg"], groups[2].Places.Order());
    }

    [Fact]
    public void A_named_folder_is_one_album_screenshots_go_by_month_and_files_without_a_date_together()
    {
        ImportItem InFolder(string folder, DateTime taken) => Item(taken) with { SourceFolder = folder };
        var groups = ImportService.Suggest(
        [
            InFolder("2010 Urlaub Berlin/20100127", new DateTime(2010, 1, 27, 10, 0, 0)),
            InFolder("2010 Urlaub Berlin/20100128", new DateTime(2010, 1, 28, 10, 0, 0)),
            InFolder("Alte Fotos/2008 Familie Olleck", new DateTime(2019, 3, 1, 10, 0, 0)), // the camera clock was wrong: the name stays as it is
            InFolder("DCIM/100CANON", new DateTime(2026, 5, 1, 9, 0, 0)),
            InFolder("2026/2026.05", new DateTime(2026, 5, 1, 11, 0, 0)), // the month folders of a phone's backup name no album
            InFolder("Urlaub Italien/2025-08", new DateTime(2025, 8, 3, 9, 0, 0)), // the album a person made, its photos by month
            Item(new DateTime(2026, 5, 3, 9, 0, 0)) with { FileName = "Screenshot_20260503.png", IsScreenshot = true },
            Item(new DateTime(2026, 5, 20, 9, 0, 0)) with { FileName = "Screenshot_20260520.png", IsScreenshot = true },
            Item(new DateTime(2026, 6, 2, 9, 0, 0)) with { FileName = "Screenshot_20260602.png", IsScreenshot = true },
            Item(new DateTime(2021, 1, 1, 9, 0, 0)) with { DateSource = ImportDateSource.FileTime },
        ], []);

        Assert.Equal(
            [
                ((DateOnly?)new DateOnly(2010, 1, 27), "Urlaub Berlin", ImportReason.Folder, 2),
                (new DateOnly(2025, 8, 3), "Urlaub Italien", ImportReason.Folder, 1),
                (new DateOnly(2026, 5, 1), "", ImportReason.Time, 2),
                (null, "2008 Familie Olleck", ImportReason.Folder, 1),
                (new DateOnly(2026, 5, 1), ImportService.ScreenshotsTitle, ImportReason.Screenshots, 2),
                (new DateOnly(2026, 6, 1), ImportService.ScreenshotsTitle, ImportReason.Screenshots, 1),
                (DateOnly.FromDateTime(AppClock.Today), ImportService.UndatedTitle, ImportReason.NoDate, 1),
            ],
            groups.Select(group => (group.Date, group.Title, group.Reason, group.Items.Count)));
    }

    [Fact]
    public void A_suggestion_finds_the_album_the_library_has_for_its_day()
    {
        AlbumRecord Album(string path) => new() { Path = path, Name = LibraryLayout.NameOf(path), Date = AlbumNames.Parse(LibraryLayout.NameOf(path)).Date, Title = AlbumNames.Parse(LibraryLayout.NameOf(path)).Title };
        var albums = new[] { Album("2025/2025.06.01 Sommer am See"), Album("2025/2025.06.02 Hafen"), Album("2025/2025.06.02 Hamburg"), Album("2025/2025.06.03 Hafen"), Album("2025/2025.06.03 Elbe") };
        var groups = ImportService.Suggest(
        [
            Item(new DateTime(2025, 6, 1, 10, 0, 0), Hamburg, "Hamburg"), // the one album of the day takes the phone's photos
            Item(new DateTime(2025, 6, 2, 10, 0, 0), Hamburg, "Hamburg"), // the album of the day and the town
            Item(new DateTime(2025, 6, 3, 10, 0, 0), Hamburg, "Hamburg"), // two albums that day, neither of the town: a new one
        ], albums);

        Assert.Equal(["2025/2025.06.01 Sommer am See", "2025/2025.06.02 Hamburg", ""], groups.Select(group => group.ExistingAlbumPath));
        Assert.Equal("Sommer am See", groups[0].Title);
    }

    [Fact]
    public void The_album_of_the_day_is_found_by_either_name_of_its_town()
    {
        // an import of before 16.12.2026 named the album after GeoNames' name (Lisbon), a German program names it Lissabon, an English one Lisbon – each finds the
        // other's album of that day beside a second album of the day, and keeps its name
        AlbumRecord Album(string path) => new() { Path = path, Name = LibraryLayout.NameOf(path), Date = AlbumNames.Parse(LibraryLayout.NameOf(path)).Date, Title = AlbumNames.Parse(LibraryLayout.NameOf(path)).Title };
        var albums = new[] { Album("2026/2026.03.08 Lisbon"), Album("2026/2026.03.08 Sintra"), Album("2026/2026.03.09 Lissabon"), Album("2026/2026.03.09 Cascais"), Album("2026/2026.03.10 Porto"), Album("2026/2026.03.10 Braga") };
        ImportItem InLisbon(DateTime taken) => Item(taken, (38.71, -9.14), GeoPlaces.TownName("PT", "Lisbon")) with { City = "Lisbon", CountryCode = "PT" };

        var german = ImportService.Suggest([InLisbon(new DateTime(2026, 3, 8, 10, 0, 0)), InLisbon(new DateTime(2026, 3, 10, 10, 0, 0))], albums);
        Assert.Equal([("2026/2026.03.08 Lisbon", "Lisbon"), ("", "Lissabon")], german.Select(group => (group.ExistingAlbumPath, group.Title))); // Porto and Braga: neither is Lisbon
        using (GermanTexts.English())
        {
            var english = ImportService.Suggest([InLisbon(new DateTime(2026, 3, 9, 10, 0, 0))], albums);
            Assert.Equal(("2026/2026.03.09 Lissabon", "Lissabon"), (english[0].ExistingAlbumPath, english[0].Title));
        }

        // a folder's name is no town: only its own name finds an album
        var folder = ImportService.Suggest([InLisbon(new DateTime(2026, 3, 8, 10, 0, 0)) with { SourceFolder = "Lissabon" }], albums);
        Assert.Equal(("", "Lissabon"), (folder[0].ExistingAlbumPath, folder[0].Title));
    }

    [Fact]
    public void Screenshots_and_files_without_a_date_are_named_in_the_language_of_the_program_and_find_their_album_by_either_name()
    {
        ImportItem Screenshot(DateTime taken) => Item(taken) with { FileName = $"Screenshot_{taken:yyyyMMdd}.png", SourcePath = $"/card/Screenshot_{taken:yyyyMMdd}.png", IsScreenshot = true };
        var undated = Item(new DateTime(2021, 1, 1, 9, 0, 0)) with { DateSource = ImportDateSource.FileTime };
        var today = DateOnly.FromDateTime(AppClock.Today);

        // as MatPhoto names them (Import.Screenshots, Import.Undated): German in a German program, English in an English one
        Assert.Equal([("Bildschirmfotos", ""), ("Ohne Datum", "")], ImportService.Suggest([Screenshot(new DateTime(2026, 5, 3, 9, 0, 0)), undated], [])
            .Select(group => (group.Title, group.ExistingAlbumPath)));
        using (GermanTexts.English())
        {
            Assert.Equal(("Screenshots", "Undated"), (ImportService.ScreenshotsTitle, ImportService.UndatedTitle));
            Assert.Equal([("Screenshots", ""), ("Undated", "")], ImportService.Suggest([Screenshot(new DateTime(2026, 5, 3, 9, 0, 0)), undated], [])
                .Select(group => (group.Title, group.ExistingAlbumPath)));
        }

        // the album of the month (of the day) an import named in the other language – or in this one – takes them under its name, also beside another album of
        // that day; another album of the day alone never does
        AlbumRecord Album(string path) => new() { Path = path, Name = LibraryLayout.NameOf(path), Date = AlbumNames.Parse(LibraryLayout.NameOf(path)).Date, Title = AlbumNames.Parse(LibraryLayout.NameOf(path)).Title };
        var albums = new[]
        {
            Album("2026/2026.05.01 Screenshots"), Album("2026/2026.05.01 Maifeiertag"), Album("2026/2026.06.01 Bildschirmfotos"), Album("2026/2026.07.01 Grillen"),
            Album("Reisen/2026.08.01 bildschirmfotos"), Album($"{today.Year}/{AlbumNames.Compose(today, "Undated", "yyyy.MM.dd")}"),
        };
        var month = new[] { new DateTime(2026, 5, 3, 9, 0, 0), new DateTime(2026, 6, 3, 9, 0, 0), new DateTime(2026, 7, 3, 9, 0, 0), new DateTime(2026, 8, 3, 9, 0, 0) };
        var german = ImportService.Suggest([.. month.Select(Screenshot), undated], albums);
        Assert.Equal(
            [
                ("2026/2026.05.01 Screenshots", "Screenshots"),
                ("2026/2026.06.01 Bildschirmfotos", "Bildschirmfotos"),
                ("", "Bildschirmfotos"),
                ("Reisen/2026.08.01 bildschirmfotos", "bildschirmfotos"),
                ($"{today.Year}/{AlbumNames.Compose(today, "Undated", "yyyy.MM.dd")}", "Undated"),
            ],
            german.Select(group => (group.ExistingAlbumPath, group.Title)));
        using (GermanTexts.English())
        {
            var english = ImportService.Suggest([.. month.Select(Screenshot), undated], albums);
            Assert.Equal(["2026/2026.05.01 Screenshots", "2026/2026.06.01 Bildschirmfotos", "", "Reisen/2026.08.01 bildschirmfotos", $"{today.Year}/{AlbumNames.Compose(today, "Undated", "yyyy.MM.dd")}"],
                english.Select(group => group.ExistingAlbumPath));
            Assert.Equal("Screenshots", english[2].Title);
        }
    }

    [Fact]
    public async Task An_english_program_puts_the_screenshots_into_the_album_a_german_one_made()
    {
        var library = Path.Combine(_data.Folder, "Bibliothek");
        Directory.CreateDirectory(library);
        await TestData.OpenFolderAsync(library, "Familie");
        var german = await ImportService.RunAsync(await ImportService.AnalyzeAsync(InboxCard.Write(Path.Combine(_data.Folder, "Handy"))), move: true);
        Assert.Contains("2025/2025.05.01 Bildschirmfotos", german.Albums);

        // the next screenshot of May in an English program: into "Bildschirmfotos", no second album "Screenshots" beside it
        var card = Path.Combine(_data.Folder, "Handy 2");
        Directory.CreateDirectory(card);
        File.WriteAllBytes(Path.Combine(card, "Screenshot_20250520-101500.png"), [.. File.ReadAllBytes(Path.Combine(library, "2025", "2025.05.01 Bildschirmfotos", "Screenshot_20250504-091500.png")), 1]);
        using (GermanTexts.English())
        {
            var plan = await ImportService.AnalyzeAsync(card);
            var screenshots = Assert.Single(plan.Groups);
            Assert.Equal(("2025/2025.05.01 Bildschirmfotos", "Bildschirmfotos"), (screenshots.ExistingAlbumPath, screenshots.Title));
            var english = await ImportService.RunAsync(plan, move: true);
            Assert.Equal(["2025/2025.05.01 Bildschirmfotos"], english.Albums);
        }

        Assert.True(File.Exists(Path.Combine(library, "2025", "2025.05.01 Bildschirmfotos", "Screenshot_20250520-101500.png")));
        Assert.False(Directory.Exists(Path.Combine(library, "2025", "2025.05.01 Screenshots")));
    }

    [MagickFact]
    public async Task A_photo_the_library_has_is_found_by_its_content_under_any_name_and_the_index_keeps_the_hash_until_the_file_changes()
    {
        var library = _data.Samples();
        await TestData.OpenFolderAsync(library);
        var lake = Path.Combine(library, "2024", "2024.07.14 Sommer am See");
        var card = Path.Combine(_data.Folder, "Karte");
        Directory.CreateDirectory(Path.Combine(card, "DCIM", "100CANON"));
        Directory.CreateDirectory(Path.Combine(card, "DCIM", "101CANON"));
        File.Copy(Path.Combine(lake, "IMG_2041.JPG"), Path.Combine(card, "DCIM", "100CANON", "Urlaub.jpg")); // renamed
        var other = File.ReadAllBytes(Path.Combine(library, "2025", "2025.05.03 Wanderung im Harz", "P1050117.JPG")).Concat("anders"u8.ToArray()).ToArray();
        File.WriteAllBytes(Path.Combine(card, "DCIM", "100CANON", "IMG_2047.JPG"), other); // a new photo with the name of one of the library
        File.WriteAllBytes(Path.Combine(card, "DCIM", "101CANON", "Kopie.JPG"), other); // twice on the card
        Assert.All(CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items, photo => Assert.Null(photo.ContentHash));

        var plan = await ImportService.AnalyzeAsync(card);

        Assert.Equal(3, plan.FileCount);
        var known = Assert.Single(plan.Duplicates, item => item.IsDuplicate);
        Assert.Equal(("Urlaub.jpg", "2024/2024.07.14 Sommer am See/IMG_2041.JPG"), (known.FileName, known.DuplicateOf));
        var twin = Assert.Single(plan.Duplicates, item => item.TwinOf.Length > 0);
        Assert.DoesNotContain(plan.Groups.SelectMany(group => group.Items), item => item.SourcePath == twin.SourcePath);
        var group = Assert.Single(plan.Groups);
        var harz = Assert.Single(group.Items);
        Assert.Equal(("Bad Harzburg", "2025/2025.05.03 Wanderung im Harz"), (group.Place, group.ExistingAlbumPath)); // the album of that day takes it

        Assert.Equal(("IMG_2047.JPG", "", ""), (harz.FileName, harz.DuplicateOf, harz.TwinOf));

        // only the library's photos of a size of the card were hashed, and the index keeps their hashes
        var sizes = new[] { known.Size, harz.Size };
        var photos = CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Everything }).Items;
        Assert.All(photos, photo => Assert.Equal(sizes.Contains(photo.Size), photo.ContentHash is not null));
        Assert.Equal(known.ContentHash, TestData.Photo("IMG_2041.JPG").ContentHash);

        // the file changes (another program saved it): the scan forgets the hash, the next import makes it again
        var original = Path.Combine(lake, "IMG_2041.JPG");
        File.AppendAllText(original, "x");
        File.SetLastWriteTimeUtc(original, DateTime.UtcNow.AddMinutes(1));
        await LibraryService.ScanAsync();
        Assert.Null(TestData.Photo("IMG_2041.JPG").ContentHash);
        var again = await ImportService.AnalyzeAsync(card);
        Assert.DoesNotContain(again.Duplicates, item => item.FileName == "Urlaub.jpg");
    }

    [MagickFact]
    public async Task A_card_is_suggested_by_time_and_place_and_goes_where_the_person_chose()
    {
        var empty = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(empty);
        await TestData.OpenFolderAsync(empty, "Neu");
        var trips = await AlbumService.CreateAsync(null, "Reisen");
        var card = Card("Karte");
        XmpSidecar.Write(Path.Combine(card, "DCIM", "100CANON", "IMG_2041.JPG"), new PhotoMarks { Rating = 3, Keywords = ["See"] }, new DevelopSettings { Exposure = 0.4 });
        var cardTime = File.GetLastWriteTimeUtc(Path.Combine(card, "DCIM", "100CANON", "IMG_2041.JPG"));

        var plan = await ImportService.AnalyzeAsync(card);

        Assert.Equal(
            [
                ("2024.07.14", "Hamburg", ImportReason.Place),
                ("2024.12.24", "", ImportReason.Time),
                ("2025.05.03", "Bad Harzburg", ImportReason.Place),
                ("2025.09.20", "", ImportReason.Time),
                ("2026.03.08", "Lissabon", ImportReason.Place), // named in the language of the program: Lissabon, not GeoNames' Lisbon
            ],
            plan.Groups.Select(group => (group.Date!.Value.ToString("yyyy.MM.dd"), group.Title, group.Reason)));
        Assert.All(plan.Groups[0].Items, item => Assert.Equal(("Hamburg", "Deutschland"), (item.Place, item.Country)));

        // the new albums into "Reisen"; Christmas into "Reisen" itself; the wedding not
        var chosen = plan with
        {
            Into = trips,
            Groups = [.. plan.Groups.Select((group, index) => index switch
            {
                1 => group with { ExistingAlbumPath = trips },
                3 => group with { Fate = ImportFate.Skip },
                _ => group,
            })],
        };
        var result = await ImportService.RunAsync(chosen, move: false);

        Assert.Equal((14, 3, 0), (result.Imported, result.Skipped, result.Failed));
        Assert.Equal(["Reisen/2024.07.14 Hamburg", "Reisen", "Reisen/2025.05.03 Bad Harzburg", "Reisen/2026.03.08 Lissabon"], result.Albums);
        Assert.Equal(3, CatalogService.Query(new PhotoQuery { Scope = PhotoScope.Explore, Explore = ExploreScope.ForPlace("PT", "Lisbon") }).TotalCount); // the index keeps GeoNames' name
        var imported = Path.Combine(empty, "Reisen", "2024.07.14 Hamburg", "IMG_2041.JPG");
        Assert.True(File.Exists(Path.Combine(empty, "Reisen", "DSC_0815.JPG")));
        Assert.False(File.Exists(Path.Combine(empty, "Reisen", "IMG_5310.JPG")));
        Assert.Equal(cardTime, File.GetLastWriteTimeUtc(imported));
        Assert.Equal(3, XmpSidecar.Read(imported)!.Marks.Rating);
        Assert.Equal(3, TestData.Photo("IMG_2041.JPG").Marks.Rating);
        Assert.NotNull(TestData.Photo("IMG_2041.JPG").ContentHash); // known from the card: the next import reads no photo of the library
        Assert.True(File.Exists(Path.Combine(card, "DCIM", "100CANON", "IMG_2041.JPG")), "copying leaves the card as it is");

        var run = Assert.Single(ImportService.History());
        Assert.Equal((card, false, 14, 3, 0, 4, false), (run.Source, run.Moved, run.Imported, run.Skipped, run.Failed, run.Albums.Count, run.Cancelled));

        // the same card again: everything is there already, but the wedding
        var second = await ImportService.AnalyzeAsync(card);
        Assert.Equal(14, second.Duplicates.Count);
        Assert.Equal("2025.09.20", Assert.Single(second.Groups).Date!.Value.ToString("yyyy.MM.dd"));
    }

    [MagickFact]
    public async Task An_english_program_names_the_albums_and_places_of_the_review_in_english()
    {
        var empty = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(empty);
        await TestData.OpenFolderAsync(empty, "Neu");
        var card = Card("Karte");
        using (GermanTexts.English())
        {
            var plan = await ImportService.AnalyzeAsync(card);
            Assert.Equal(["Hamburg", "", "Bad Harzburg", "", "Lisbon"], plan.Groups.Select(group => group.Title));
            Assert.All(plan.Groups[0].Items, item => Assert.Equal(("Hamburg", "Germany"), (item.Place, item.Country)));
            Assert.Equal(["Lisbon"], plan.Groups[4].Places);
            Assert.Equal("Lisbon", plan.Groups[4].Place);
            var result = await ImportService.RunAsync(plan, move: false);
            Assert.Contains("2026/2026.03.08 Lisbon", result.Albums);
        }

        // the index keeps the same name whatever the program speaks; Entdecken shows it in German now
        var lisbon = Assert.Single(ExploreService.Explore().Places, card => card.Scope == ExploreScope.ForPlace("PT", "Lisbon"));
        Assert.Equal(("Lissabon", "Portugal", 3), (lisbon.Title, lisbon.Subtitle, lisbon.Count));
    }

    [MagickFact]
    public async Task A_place_that_is_gone_is_told_at_its_field_and_imports_nothing()
    {
        var empty = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(empty);
        await TestData.OpenFolderAsync(empty, "Neu");
        var card = Card("Karte");
        var plan = await ImportService.AnalyzeAsync(card);

        var error = await Assert.ThrowsAsync<BusinessException>(() => ImportService.RunAsync(plan with { Into = "Gibt es nicht" }, move: false));
        Assert.Equal("Into", error.Field);
        Assert.Equal(0, CatalogService.Count(PhotoScope.All));
        Assert.Empty(ImportService.History());
    }

    [MagickFact]
    public async Task Moving_empties_the_card_its_sidecars_and_the_folders_left_empty_but_keeps_what_was_not_imported()
    {
        var empty = Path.Combine(_data.Folder, "Leer");
        Directory.CreateDirectory(empty);
        await TestData.OpenFolderAsync(empty, "Neu");
        var card = Card("Karte");
        var camera = Path.Combine(card, "DCIM", "100CANON");
        XmpSidecar.Write(Path.Combine(camera, "IMG_2041.JPG"), new PhotoMarks { Rating = 2 }, DevelopSettings.Default);
        File.Move(LibraryLayout.SidecarOf(Path.Combine(camera, "IMG_2041.JPG")), LibraryLayout.AdobeSidecarOf(Path.Combine(camera, "IMG_2041.JPG"))); // Lightroom's name
        File.WriteAllText(Path.Combine(camera, "Thumbs.db"), "");
        Directory.CreateDirectory(Path.Combine(card, "DCIM", "101CANON"));
        File.WriteAllText(Path.Combine(card, "DCIM", "101CANON", "notizen.txt"), "bleibt");

        var plan = await ImportService.AnalyzeAsync(card);
        var lisbon = plan.Groups.Single(group => group.Title == "Lissabon");
        var result = await ImportService.RunAsync(plan with { Groups = [.. plan.Groups.Select(group => group == lisbon ? group with { Fate = ImportFate.Skip } : group)] }, move: true);

        Assert.Equal(14, result.Imported);
        Assert.False(File.Exists(Path.Combine(camera, "IMG_2041.JPG")));
        Assert.False(File.Exists(Path.Combine(camera, "IMG_2041.xmp")));
        Assert.Equal(2, XmpSidecar.Read(Path.Combine(empty, "2024", "2024.07.14 Hamburg", "IMG_2041.JPG"))!.Marks.Rating);
        Assert.True(File.Exists(Path.Combine(camera, "PXL_20260308_101500.jpg")), "what was not imported stays");

        // all photos of a folder gone: it goes with what the system left in it; the source itself and a folder with something else stay
        File.Delete(Path.Combine(camera, "PXL_20260308_101500.jpg"));
        File.Delete(Path.Combine(camera, "PXL_20260308_143000.jpg"));
        var rest = await ImportService.AnalyzeAsync(card);
        await ImportService.RunAsync(rest, move: true);
        Assert.False(Directory.Exists(camera));
        Assert.True(Directory.Exists(Path.Combine(card, "DCIM", "101CANON")));
        Assert.True(Directory.Exists(card));
        Assert.True(ImportService.History()[0].Moved);
    }

    [MagickFact]
    public async Task Into_matphoto_the_sidecar_comes_along_and_matphoto_keeps_one_copy_of_a_file()
    {
        var server = new FakeMatPhoto();
        MatPhotoClient.HandlerFactory = () => server;
        await OpenMatPhotoAsync();
        var card = Card("Karte");
        var lake = Path.Combine(card, "DCIM", "100CANON", "IMG_2052.JPG"); // IMG_2041 and IMG_2047 are on the server already (under other contents)
        XmpSidecar.Write(lake, new PhotoMarks { Rating = 4, Keywords = ["See"] }, new DevelopSettings { Exposure = 0.3 });

        var plan = await ImportService.AnalyzeAsync(card);
        var hamburg = plan.Groups.Single(group => group.Date == new DateOnly(2024, 7, 14)); // MatPhoto's album of that day takes them
        var stale = plan; // a second window, analysed before the first import ran
        var result = await ImportService.RunAsync(plan with { Groups = [hamburg] }, move: false);

        Assert.Equal(4, result.Imported);
        Assert.Equal("2024/2024.07.14 Sommer am See", hamburg.ExistingAlbumPath);
        Assert.Contains(server.Uploads, upload => upload == ("IMG_2052.JPG", "2024/2024.07.14 Sommer am See", "skip", true));
        var photo = TestData.Photo("IMG_2052.JPG");
        Assert.Equal((4, 0.3), (photo.Marks.Rating, server.Sidecar(photo.RemoteId!).Exposure));
        Assert.Equal(ContentHash.Of(lake, MediaKind.Photo), photo.ContentHash); // MatPhoto answered it
        Assert.DoesNotContain(server.Requests, request => request.EndsWith("/marks", StringComparison.Ordinal)); // the sidecar did it

        // the next look at the card finds them by the hash MatPhoto told – no original is fetched
        var again = await ImportService.AnalyzeAsync(card);
        Assert.Equal(4, again.Duplicates.Count);
        Assert.DoesNotContain(server.Requests, request => request.EndsWith("/original", StringComparison.Ordinal));

        // the stale plan uploads them again: MatPhoto answers the photos it has, nothing is written twice, the card keeps them although they were to be moved
        var twice = await ImportService.RunAsync(stale with { Groups = [hamburg] }, move: true);
        Assert.Equal((0, 4), (twice.Imported, twice.AlreadyThere));
        Assert.Equal(4, CatalogService.Count(PhotoScope.All) - 3);
        Assert.True(File.Exists(lake));
    }

    [MagickFact]
    public async Task A_matphoto_without_sidecars_in_uploads_gets_the_marks_of_the_sidecar_the_usual_way()
    {
        var server = new FakeMatPhoto { KnowsUploadExtras = false };
        MatPhotoClient.HandlerFactory = () => server;
        await OpenMatPhotoAsync();
        var card = Card("Karte");
        var lake = Path.Combine(card, "DCIM", "100CANON", "IMG_2052.JPG");
        XmpSidecar.Write(lake, new PhotoMarks { Rating = 4, Keywords = ["See"] }, DevelopSettings.Default);

        var plan = await ImportService.AnalyzeAsync(card);
        await ImportService.RunAsync(plan with { Groups = [plan.Groups.Single(group => group.Date == new DateOnly(2024, 7, 14))] }, move: true);

        var photo = TestData.Photo("IMG_2052.JPG");
        Assert.Equal(4, server.Media(photo.RemoteId!).Marks!.Rating);
        Assert.Equal(["See"], server.Media(photo.RemoteId!).Marks!.Keywords);
        Assert.Equal(4, photo.Marks.Rating);
        Assert.False(File.Exists(LibraryLayout.SidecarOf(lake)), "moved: the sidecar left the card with its photo");
    }

    private static ImportItem Item(DateTime taken, (double Lat, double Lon)? position = null, string? place = null) => new()
    {
        SourcePath = $"/card/{taken:yyyyMMddHHmmss}.jpg",
        FileName = $"{taken:yyyyMMddHHmmss}.jpg",
        TakenDate = taken,
        Latitude = position?.Lat,
        Longitude = position?.Lon,
        Place = place,
    };

    /// <summary>The sample photos on a card as a camera writes them: all in <c>DCIM/100CANON</c>, with their file times.</summary>
    private string Card(string name)
    {
        var samples = _data.Samples(name + "-Fotos");
        var camera = Path.Combine(_data.Folder, name, "DCIM", "100CANON");
        Directory.CreateDirectory(camera);
        foreach (var file in Directory.EnumerateFiles(samples, "*", SearchOption.AllDirectories).Where(file => MediaFormats.IsMedia(Path.GetFileName(file))))
        {
            var target = Path.Combine(camera, Path.GetFileName(file));
            File.Copy(file, target);
            File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(file));
        }

        return Path.Combine(_data.Folder, name);
    }

    private static async Task OpenMatPhotoAsync()
    {
        var library = LibraryService.Save(new LibraryInput
        {
            Name = "Familie",
            Kind = LibraryKind.MatPhoto,
            ServerUrl = "https://photo.example.com",
            RemoteLibraryId = FakeMatPhoto.LibraryId,
            AccountName = "anna@example.com",
            Token = FakeMatPhoto.Token,
        });
        await LibraryService.OpenAsync(library.Id);
        await LibraryService.ScanAsync();
    }
}
