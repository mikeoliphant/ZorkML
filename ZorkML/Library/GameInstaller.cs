namespace ZorkML
{
    /// <summary>
    /// Puts games in the games folder, each in a folder of its own. A downloaded one has with it what's known about it, its cover,
    /// and what else came with it. The game's saves go there too (<see cref="GameSaves"/>).
    /// </summary>
    /// <remarks>
    /// Everything is made in a folder that the library doesn't show, and only gets its name when it's complete. Nothing that's
    /// there already is changed or replaced.
    /// </remarks>
    public class GameInstaller(GameLibrary library)
    {
        // a virus scanner can hold on to new files for a moment
        private const int MaxMoveRetries = 10;
        private static readonly TimeSpan MoveRetryDelay = TimeSpan.FromMilliseconds(200);

        /// <summary>Adds a game, or another version of one that's there.</summary>
        /// <param name="fileName">What the file was called where it comes from.</param>
        /// <param name="file">A story file, or a zip with at least one in it.</param>
        /// <param name="mainFile">Which file in the zip is the game, if that's known. Otherwise null or empty.</param>
        /// <param name="cover">Its cover, as an image file, or null.</param>
        /// <returns>The paths of its stories: more than one if a zip has several, and it's not known which is the game.</returns>
        /// <exception cref="IOException">It isn't a game that can be played, or can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">It can't be written.</exception>
        public IReadOnlyList<string> Install(GameInfo info, string fileName, byte[] file, string? mainFile, byte[]? cover)
        {
            string newFolder = NewHiddenFolder();
            bool isZip = GameArchive.IsZip(file);

            try
            {
                Directory.CreateDirectory(newFolder);

                if (isZip)
                {
                    GameArchive.Unpack(file, newFolder);
                }
                else
                {
                    File.WriteAllBytes(Path.Combine(newFolder, StoryNameFor(fileName, file)), file);
                }

                // relative to the folder, which is going to move
                List<string> stories = [.. FindStories(newFolder, mainFile).Select(path => Path.GetRelativePath(newFolder, path))];

                if (library.FindFolder(info) is not string gameFolder)
                {
                    WriteDetails(newFolder, info, cover);

                    string folder = Path.Combine(library.Folder, FindFreeFolder(info));

                    Move(() => Directory.Move(newFolder, folder));

                    return [.. stories.Select(story => Path.Combine(folder, story))];
                }

                IReadOnlyList<string> known = GameLibrary.FindStories(gameFolder);

                List<string> same = [.. stories
                    .Select(story => known.FirstOrDefault(path => GameLibrary.HaveSameContents(path, Path.Combine(newFolder, story))))
                    .OfType<string>()];

                if (same.Count == stories.Count)
                {
                    return same;
                }

                if (isZip)
                {
                    // its extras may be called the same as those of another version
                    string name = FileNames.MakeFree(FileNames.MakeSafe(Path.GetFileNameWithoutExtension(fileName)),
                                                     name => Path.Exists(Path.Combine(gameFolder, name)));

                    string folder = Path.Combine(gameFolder, name);

                    Move(() => Directory.Move(newFolder, folder));

                    return [.. stories.Select(story => Path.Combine(folder, story))];
                }

                string storyPath = Path.Combine(gameFolder, FindFreeStoryName(stories[0], known));

                Move(() => File.Move(Path.Combine(newFolder, stories[0]), storyPath));

                return [storyPath];
            }
            finally
            {
                RemoveFolder(newFolder);
            }
        }

        /// <summary>
        /// Adds a copy of the player's own story file, with copies of the saves it has. The game is called what the file is called:
        /// there's no <see cref="GameInfo"/>, so renaming its folder renames it.
        /// </summary>
        /// <returns>The path of the copy, or of the same file if that's in the games folder already.</returns>
        /// <exception cref="IOException">It isn't a game that can be played, or can't be read or written.</exception>
        /// <exception cref="UnauthorizedAccessException">It can't be read or written.</exception>
        public string InstallCopy(string storyPath)
        {
            byte[] story = File.ReadAllBytes(storyPath);

            if (StoryFile.FindProblem(story) is string problem)
            {
                throw new IOException(problem);
            }

            if (library.FindSame(storyPath) is LibraryGame same)
            {
                return same.Path;
            }

            string newFolder = NewHiddenFolder();
            string fileName = StoryNameFor(Path.GetFileName(storyPath), story);

            try
            {
                Directory.CreateDirectory(newFolder);

                string copy = Path.Combine(newFolder, fileName);

                File.WriteAllBytes(copy, story);

                new GameSaves(storyPath).CopyTo(new GameSaves(copy));

                GameInfo info = new(Path.GetFileNameWithoutExtension(fileName), "", null);
                string folder = Path.Combine(library.Folder, FindFreeFolder(info));

                Move(() => Directory.Move(newFolder, folder));

                return Path.Combine(folder, fileName);
            }
            finally
            {
                RemoveFolder(newFolder);
            }
        }

        /// <summary>Adds a file that the player chose, of which there are only the name and the contents: a story, or a zip with some.</summary>
        /// <returns>The paths of its stories, as for <see cref="Install"/>.</returns>
        /// <exception cref="IOException">It isn't a game that can be played, or can't be written.</exception>
        /// <exception cref="UnauthorizedAccessException">It can't be written.</exception>
        public IReadOnlyList<string> InstallFile(string name, byte[] contents)
        {
            if (GameArchive.IsZip(contents))
            {
                return Install(new GameInfo(Path.GetFileNameWithoutExtension(name), "", null), name, contents, null, null);
            }

            // for its name, and to find out whether it's there already
            string folder = Path.Combine(Path.GetTempPath(), $"add-{Guid.NewGuid():N}");
            string copy = Path.Combine(folder, FileNames.MakeSafe(name));

            Directory.CreateDirectory(folder);

            try
            {
                File.WriteAllBytes(copy, contents);

                return [InstallCopy(copy)];
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }

        private string NewHiddenFolder() => Path.Combine(library.Folder, $"{GameLibrary.HiddenPrefix}download-{Guid.NewGuid():N}");

        /// <summary>The name for a story file, with an extension that it's found by.</summary>
        private static string StoryNameFor(string fileName, byte[] story)
        {
            string name = FileNames.MakeSafe(fileName);

            return GameLibrary.HasStoryExtension(name) ? name : Path.GetFileNameWithoutExtension(name) + ExtensionFor(story);
        }

        private static string ExtensionFor(byte[] story) => (StoryFile.IsBlorb(story), StoryFile.IsGlulx(story)) switch
        {
            (true, true) => ".gblorb",
            (true, false) => ".zblorb",
            (false, true) => ".ulx",
            _ => $".z{StoryFile.FindVersion(story)}",
        };

        /// <summary>The stories in a folder that can be played, or only the main one if it's known.</summary>
        /// <exception cref="IOException">There are none, for the reason in the message.</exception>
        private static List<string> FindStories(string folder, string? mainFile)
        {
            List<string> stories = [];
            List<(string Path, string Extension)> unnamed = [];
            string? problem = null;

            foreach (string path in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
            {
                byte[] file = File.ReadAllBytes(path);

                if (StoryFile.FindProblem(file) is string itsProblem)
                {
                    // that it's no story at all says nothing about the others
                    problem = itsProblem == StoryFile.NeedsGraphics ? itsProblem : problem;
                }
                else if (GameLibrary.HasStoryExtension(path))
                {
                    stories.Add(path);
                }
                else if (StoryFile.IsBlorb(file) || StoryFile.IsGlulx(file) || StoryFile.HasSerialNumber(file))
                {
                    unnamed.Add((path, ExtensionFor(file)));
                }
            }

            // some old ones have another extension, such as Infocom's .DAT
            if (stories.Count == 0)
            {
                foreach ((string path, string extension) in unnamed)
                {
                    string story = Path.ChangeExtension(path, extension);

                    if (!File.Exists(story))
                    {
                        File.Move(path, story);

                        stories.Add(story);
                    }
                }
            }

            if (stories.Count == 0)
            {
                throw new IOException(problem ?? StoryFile.NotAStory);
            }

            string mainName = Path.GetFileNameWithoutExtension(mainFile ?? "");

            List<string> main = [.. stories.Where(path => Path.GetFileNameWithoutExtension(path).Equals(mainName, StringComparison.OrdinalIgnoreCase))];

            return main.Count == 1 ? main : stories;
        }

        private static void WriteDetails(string folder, GameInfo info, byte[]? cover)
        {
            info.Write(folder);

            if (cover == null)
            {
                return;
            }

            string extension = cover.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']) ? ".png"
                             : cover.AsSpan().StartsWith("GIF8"u8) ? ".gif"
                             : ".jpg";

            string path = Path.Combine(folder, "cover" + extension);

            // the game can have come with one
            if (!File.Exists(path))
            {
                File.WriteAllBytes(path, cover);
            }
        }

        /// <summary>A name for a new game's folder: its title, with the author if another game has that title.</summary>
        private string FindFreeFolder(GameInfo info)
        {
            bool isTaken(string name) => Path.Exists(Path.Combine(library.Folder, name)) ||
                                         name.Equals(GameSaves.FolderName, StringComparison.OrdinalIgnoreCase);

            // "Zork I - The Great Underground Empire" rather than "Zork I_ The Great Underground Empire"
            string readable = info.Title.Replace(": ", " - ").Replace("?", "").Replace("\"", "");

            // one that starts like this isn't shown
            string title = FileNames.MakeSafe(readable.TrimStart(GameLibrary.HiddenPrefix, ' '));

            if (!isTaken(title))
            {
                return title;
            }

            return FileNames.MakeFree(FileNames.MakeSafe(info.Author.Length > 0 ? $"{title} ({info.Author})" : title), isTaken);
        }

        /// <summary>
        /// A file name for another version of a game. The extension isn't enough to tell them apart: the folder with the saves is
        /// named without it.
        /// </summary>
        private static string FindFreeStoryName(string fileName, IReadOnlyList<string> known)
        {
            HashSet<string> taken = new(known.Select(path => Path.GetFileNameWithoutExtension(path)), StringComparer.OrdinalIgnoreCase);

            return FileNames.MakeFree(Path.GetFileNameWithoutExtension(fileName), taken.Contains) + Path.GetExtension(fileName);
        }

        private static void Move(Action move)
        {
            for (int retries = 0; ; retries++)
            {
                try
                {
                    move();

                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && retries < MaxMoveRetries)
                {
                    Thread.Sleep(MoveRetryDelay);
                }
            }
        }

        private static void RemoveFolder(string folder)
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the library doesn't show it
            }
        }
    }
}
