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
}
