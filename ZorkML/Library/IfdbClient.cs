using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ZorkML
{
    /// <summary>A game that a search on IFDB found.</summary>
    /// <param name="Id">IFDB's own id of it (its "TUID").</param>
    /// <param name="Year">When it was published, or empty.</param>
    /// <param name="Rating">The average, from 1 to 5; null if nobody has rated it.</param>
    /// <param name="CoverAddress">Its cover art, or null if there's none.</param>
    public record IfdbGame(string Id, string Title, string Author, string Year, double? Rating, int RatingCount, Uri? CoverAddress)
    {
        /// <summary>Its page, for people.</summary>
        public string PageAddress => $"https://ifdb.org/viewgame?id={Uri.EscapeDataString(Id)}";
    }

    /// <summary>One page of what a search found.</summary>
    /// <param name="HasMore">Whether there may be another page.</param>
    public record IfdbPage(IReadOnlyList<IfdbGame> Games, bool HasMore);

    /// <summary>What IFDB has on a game beyond what a search says.</summary>
    /// <param name="Description">Plain text, with line breaks. Can be empty.</param>
    /// <param name="Downloads">The files that ZorkML can play, as far as can be told before downloading them.</param>
    /// <param name="Problem">Why there are none, or null if there are.</param>
    public record IfdbDetails(string Description, string Genre, IReadOnlyList<IfdbDownload> Downloads, string? Problem);

    /// <summary>A story file that can be downloaded. It isn't on IFDB itself, but where <paramref name="Address"/> says.</summary>
    /// <param name="Title">What IFDB calls it, such as "Story File".</param>
    /// <param name="Description">More about it, such as which release it is. Can be empty.</param>
    /// <param name="IsZip">Whether it's in a zip file, maybe with others.</param>
    /// <param name="MainFile">Which file in the zip it is. Empty if that's not known.</param>
    public record IfdbDownload(string Title, string Description, Uri Address, bool IsZip = false, string MainFile = "")
    {
        public string FileName => Path.GetFileName(Uri.UnescapeDataString(Address.AbsolutePath));
    }

    /// <summary>
    /// Finds games on the Interactive Fiction Database (https://ifdb.org/api/), and downloads them from where it says they are.
    /// </summary>
    /// <remarks>
    /// IFDB asks for few requests, each for something that a user does. So a search is only made when the player asks for it, and
    /// what was received is kept for as long as this is.
    /// <para>Everything here throws an <see cref="IOException"/> with a message for the player if it fails.</para>
    /// </remarks>
    public partial class IfdbClient
    {
        private const string SearchAddress = "https://ifdb.org/search?json&game&searchfor=";
        private const string GameAddress = "https://ifdb.org/viewgame?json&id=";

        // IFDB's names for the formats, "Z-Code" and "Z-Code/Blorb" and the same for Glulx, in a search. It has no "or", so each is a
        // search of its own.
        private static readonly string[] FormatFilters = ["format:z-code*", "format:glulx*"];

        // and in the details of a game
        private static readonly string[] Formats = ["zcode", "blorb/zcode", "glulx", "blorb/glulx"];

        // how many it sends at once; a game can be among them several times
        private const int PageSize = 100;

        // the longest side, in pixels
        private const int CoverSize = 400;

        private const int MaxAnswerSize = 16 << 20;

        // more than any story; a Blorb with much sound can be some tens of megabytes
        private const int MaxStorySize = 128 << 20;

        // without anything arriving
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(30);

        private static readonly HttpClient Client = CreateClient();

        private readonly ConcurrentDictionary<string, byte[]> answers = new();

        private static HttpClient CreateClient()
        {
            HttpClient client = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
            {
                Timeout = Timeout.InfiniteTimeSpan,
            };

            // IFDB refuses requests that don't have one of their own
            client.DefaultRequestHeaders.UserAgent.ParseAdd("ZorkML (+https://github.com/mikeoliphant/ZorkML)");

            return client;
        }

        /// <summary>Searches for games that ZorkML can play.</summary>
        /// <param name="words">As in IFDB's own search, so "genre:mystery" works too. Empty for all games, the best rated first.</param>
        /// <param name="page">From 1.</param>
        public async Task<IfdbPage> SearchAsync(string words, int page, CancellationToken cancellationToken)
        {
            words = words.Trim();

            List<FoundGame>[] found = await Task.WhenAll(FormatFilters.Select(filter =>
                SearchFormatAsync($"{words} {filter}".Trim(), page, cancellationToken)));

            // IFDB sorts by rating if there are no words, and by what fits best if there are, but doesn't say how well that is
            IEnumerable<FoundGame> sorted = words.Length == 0
                ? found.SelectMany(games => games).OrderByDescending(each => each.Stars)
                : found.SelectMany(games => games.Index())
                       .OrderByDescending(each => each.Item.Game.Title.Contains(words, StringComparison.OrdinalIgnoreCase))
                       .ThenBy(each => each.Index)
                       .ThenByDescending(each => each.Item.Stars)
                       .Select(each => each.Item);

            // one that's there in both formats was found twice
            List<IfdbGame> games = [.. sorted.Select(each => each.Game).Where(game => game.Id.Length > 0).DistinctBy(game => game.Id)];

            return new IfdbPage(games, found.Any(games => games.Count >= PageSize));
        }

        /// <param name="Stars">What IFDB sorts by: the rating, less if there are only a few.</param>
        private record FoundGame(IfdbGame Game, double Stars);

        private async Task<List<FoundGame>> SearchFormatAsync(string query, int page, CancellationToken cancellationToken)
        {
            using JsonDocument answer = await AskAsync($"{SearchAddress}{Uri.EscapeDataString(query)}&pg={page}", cancellationToken);

            if (!answer.RootElement.TryGetProperty("games", out JsonElement found) || found.ValueKind != JsonValueKind.Array)
            {
                throw new IOException("IFDB sent an answer that can't be read.");
            }

            return [.. found.EnumerateArray().Select(game => new FoundGame(ReadGame(game), ReadStars(game)))];
        }

        private static double ReadStars(JsonElement game)
        {
            JsonElement stars = Child(game, "starSort");

            return stars.ValueKind == JsonValueKind.Number ? stars.GetDouble() : 0;
        }

        public async Task<IfdbDetails> GetDetailsAsync(IfdbGame game, CancellationToken cancellationToken)
        {
            using JsonDocument answer = await AskAsync(GameAddress + Uri.EscapeDataString(game.Id), cancellationToken);

            JsonElement bibliographic = Child(answer.RootElement, "bibliographic");
            JsonElement links = Child(Child(Child(answer.RootElement, "ifdb"), "downloads"), "links");

            List<IfdbDownload> downloads = [];
            bool needsGraphics = false;
            bool isPacked = false;
            bool isElsewhere = false;

            foreach (JsonElement link in links.ValueKind == JsonValueKind.Array ? links.EnumerateArray() : default)
            {
                bool isStory = Child(link, "isGame").ValueKind == JsonValueKind.True && Formats.Contains(Text(link, "format"));

                if (!isStory || !TryGetAddress(Text(link, "url"), out Uri? address))
                {
                    continue;
                }

                string compression = Text(link, "compression");

                IfdbDownload download = new(PlainText(Text(link, "title")), PlainText(Text(link, "desc")), address,
                                            compression == "zip", Text(link, "compressedPrimary"));

                if (compression.Length > 0 && !download.IsZip)
                {
                    isPacked = true;
                }
                else if (Path.GetExtension(download.FileName).Equals(".z6", StringComparison.OrdinalIgnoreCase))
                {
                    needsGraphics = true;
                }
                else if (!IsFile(download))
                {
                    isElsewhere = true;
                }
                else
                {
                    downloads.Add(download);
                }
            }

            // the first is the one that's offered: rather the game alone, if there's a choice
            downloads = [.. downloads.OrderBy(download => download.IsZip)];

            string? problem = downloads.Count > 0 ? null
                            : needsGraphics ? StoryFile.NeedsGraphics
                            : isPacked ? "This game comes in a kind of archive that ZorkML can't open. You can get it from its page on IFDB."
                            : isElsewhere ? "This game is on a website that ZorkML can't download from. You can get it from its page on IFDB."
                            : "There's no file of this game that ZorkML can download.";

            return new IfdbDetails(PlainText(Text(bibliographic, "description")), PlainText(Text(bibliographic, "genre")), downloads, problem);
        }

        /// <summary>
        /// Whether a link clearly leads to the file itself. Others lead to a page to download it from, as on itch.io or Google Drive.
        /// </summary>
        private static bool IsFile(IfdbDownload download) =>
            GameLibrary.HasStoryExtension(download.FileName) ||
            Path.GetExtension(download.FileName).Equals(".zip", StringComparison.OrdinalIgnoreCase);

        /// <summary>A game's cover art, as an image file. Null if it has none.</summary>
        public async Task<byte[]?> GetCoverAsync(IfdbGame game, CancellationToken cancellationToken)
        {
            if (game.CoverAddress == null)
            {
                return null;
            }

            return await GetAnswerAsync($"{game.CoverAddress}&thumbnail={CoverSize}x{CoverSize}", cancellationToken);
        }

        /// <summary>Downloads a game into the games folder, with its cover.</summary>
        /// <returns>The paths of its stories, as <see cref="GameInstaller.Install"/> gives them.</returns>
        public async Task<IReadOnlyList<string>> DownloadAsync(IfdbGame game, IfdbDownload download, GameLibrary library,
                                                               CancellationToken cancellationToken)
        {
            byte[] file = await ReceiveAsync(download.Address, MaxStorySize, cancellationToken);

            // some sites show a page about the file instead
            if (file.AsSpan().TrimStart("\uFEFF \t\r\n"u8).StartsWith("<"u8))
            {
                throw new IOException("The link leads to a web page, not to the game. You can get it from its page on IFDB.");
            }

            byte[]? cover = null;

            try
            {
                cover = await GetCoverAsync(game, cancellationToken);
            }
            catch (IOException)
            {
                // the game is what matters
            }

            try
            {
                return new GameInstaller(library).Install(new GameInfo(game.Title, game.Author, game.Id), download.FileName, file,
                                                          download.MainFile, cover);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException(ex.Message, ex);
            }
        }

        private async Task<JsonDocument> AskAsync(string address, CancellationToken cancellationToken)
        {
            byte[] answer = await GetAnswerAsync(address, cancellationToken);

            try
            {
                return JsonDocument.Parse(answer);
            }
            catch (JsonException ex)
            {
                // it may be better the next time
                answers.TryRemove(address, out _);

                throw new IOException("IFDB sent an answer that can't be read.", ex);
            }
        }

        /// <summary>What IFDB has at an address: from before, if it was asked already.</summary>
        private async Task<byte[]> GetAnswerAsync(string address, CancellationToken cancellationToken)
        {
            if (answers.TryGetValue(address, out byte[]? known))
            {
                return known;
            }

            byte[] answer = await ReceiveAsync(new Uri(address), MaxAnswerSize, cancellationToken);

            answers[address] = answer;

            return answer;
        }

        private static async Task<byte[]> ReceiveAsync(Uri address, int maxSize, CancellationToken cancellationToken)
        {
            using CancellationTokenSource waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            waiting.CancelAfter(MaxWait);

            try
            {
                using HttpResponseMessage response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, waiting.Token);

                if (!response.IsSuccessStatusCode)
                {
                    throw new IOException(response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone
                        ? $"It isn't on {address.Host} any more."
                        : $"{address.Host} refused the request ({(int)response.StatusCode}).");
                }

                await using Stream source = await response.Content.ReadAsStreamAsync(waiting.Token);

                using MemoryStream target = new();

                byte[] buffer = new byte[1 << 16];
                int count;

                while ((count = await source.ReadAsync(buffer, waiting.Token)) > 0)
                {
                    waiting.CancelAfter(MaxWait);

                    target.Write(buffer, 0, count);

                    if (target.Length > maxSize)
                    {
                        throw new IOException("The file is too large.");
                    }
                }

                return target.ToArray();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new IOException($"{address.Host} doesn't answer.");
            }
            catch (HttpRequestException ex)
            {
                throw new IOException($"There's no connection to {address.Host}.", ex);
            }
        }

        private static IfdbGame ReadGame(JsonElement game)
        {
            string published = Text(Child(game, "published"), "machine");

            JsonElement rating = Child(game, "averageRating");
            JsonElement count = Child(game, "numRatings");

            return new IfdbGame(
                Text(game, "tuid"),
                PlainText(Text(game, "title")),
                PlainText(Text(game, "author")),
                published.Length >= 4 ? published[..4] : "",
                rating.ValueKind == JsonValueKind.Number ? rating.GetDouble() : null,
                count.ValueKind == JsonValueKind.Number && count.TryGetInt32(out int number) ? number : 0,
                TryGetAddress(Text(game, "coverArtLink"), out Uri? cover) ? cover : null);
        }

        /// <summary>A web address. Others could be anything, such as a file on this PC.</summary>
        private static bool TryGetAddress(string text, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Uri? address) =>
            Uri.TryCreate(text, UriKind.Absolute, out address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);

        /// <summary>A part of an object, or an undefined element if it isn't there.</summary>
        private static JsonElement Child(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out JsonElement child) ? child : default;

        private static string Text(JsonElement parent, string name)
        {
            JsonElement child = Child(parent, name);

            return child.ValueKind == JsonValueKind.String ? child.GetString()! : "";
        }

        /// <summary>The text of a piece of HTML, with its line breaks and paragraphs, and without what IFDB hides as a spoiler.</summary>
        public static string PlainText(string html)
        {
            string text = Spoiler().Replace(html, "(spoiler)");

            // a line break in HTML's source is only a space
            text = Spaces().Replace(text, " ");
            text = LineBreak().Replace(text, "\n");
            text = Paragraph().Replace(text, "\n\n");
            text = WebUtility.HtmlDecode(Tag().Replace(text, "")).Replace('\u00A0', ' ');

            text = SpacesAroundBreak().Replace(text, "\n");

            return ManyBreaks().Replace(text, "\n\n").Trim();
        }

        [GeneratedRegex(@"<spoiler\b[^>]*>.*?</spoiler\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex Spoiler();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();

        [GeneratedRegex(@"<br\b[^>]*>|</li\s*>", RegexOptions.IgnoreCase)]
        private static partial Regex LineBreak();

        [GeneratedRegex(@"</?(p|div|ul|ol|blockquote)\b[^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex Paragraph();

        // not any "<", which can be in the text too
        [GeneratedRegex(@"</?[a-z][^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex Tag();

        [GeneratedRegex(@" *\n *")]
        private static partial Regex SpacesAroundBreak();

        [GeneratedRegex(@"\n{3,}")]
        private static partial Regex ManyBreaks();
    }
}
