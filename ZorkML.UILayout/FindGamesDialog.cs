using UILayout;

namespace ZorkML.UILayout
{
    /// <summary>
    /// Finds games on IFDB: a search, what it found, and what there is on the selected one, with a button that downloads it to
    /// the games folder, and then plays it. A game that the player has already can be opened from here too. In a narrow window, as on a phone, it's either the list or the selected game.
    /// </summary>
    /// <remarks>
    /// Everything from the network comes from tasks that <see cref="HandleInput"/> looks at each frame. A task that isn't wanted
    /// any more, because the player went on to something else, is stopped and forgotten.
    /// </remarks>
    public class FindGamesDialog : InputDialog
    {
        // around the dialog, which takes the rest of the window
        private const float Margins = 24;
        private const float NarrowMargins = 6;

        // with less than this, there's no room for the list and a game side by side
        private const float MinWidthForBoth = 640;

        // with less than this, such as a phone held sideways, everything has to be small
        private const float MinUsualHeight = 500;

        // the list's part of the width, until the divider is dragged
        private const float ListShare = 0.4f;

        private const float CoverSize = 150;
        private const float NarrowCoverSize = 100;
        private const float LowCoverSize = 80;

        // fits most file names
        private const float StoryListWidth = 280;

        private const string DefaultNote = "Games belong to their authors. IFDB says where they are.";

        // before asking about a game, in case the player is only passing it with the cursor keys
        private static readonly TimeSpan SelectDelay = TimeSpan.FromMilliseconds(250);

        private readonly IfdbClient client;
        private readonly GameLibrary library;
        private readonly Action<string> play;

        private readonly TextBox searchBox;
        private readonly FoundGameList list;
        private readonly FittedTextBlock status;
        private readonly TextButton moreButton;

        private readonly HorizontalStack searchRow;
        private readonly TextButton backButton;
        private readonly VerticalStack contents;
        private readonly SplitPanel split;
        private readonly VerticalStack found;
        private readonly Dock right;

        // whether there's no room for both sides, and if so, whether it's the game that shows; null before the first time
        private bool? isNarrow;
        private bool isLow;
        private bool isGameShown;

        private readonly VerticalStack details;
        private readonly CoverView cover;
        private readonly FittedTextBlock title;
        private readonly FittedTextBlock author;
        private readonly FittedTextBlock genre;
        private readonly FittedTextBlock rating;
        private readonly ConsoleView description;
        private readonly DropDown<IfdbDownload> files;
        private readonly FittedTextBlock source;
        private readonly FittedTextBlock note;
        private readonly TextButton downloadButton;
        private readonly HorizontalStack buttons;

        // what's going on, or null
        private Task<IfdbPage>? search;
        private Task<IfdbDetails>? loading;
        private Task<UIImage?>? coverLoading;
        private Task<IReadOnlyList<string>>? downloading;

        // to stop them; a download goes on when another game is selected, but not when the dialog is closed
        private readonly CancellationTokenSource closing = new();
        private CancellationTokenSource searching = new();
        private CancellationTokenSource selecting = new();

        // the search that the list shows
        private string words = "";
        private int page;

        private IfdbGame? shown;
        private IfdbDownload? downloadingFile;

        // where the files are that were downloaded, and what went wrong with others
        private readonly Dictionary<Uri, IReadOnlyList<string>> paths = [];
        private readonly Dictionary<Uri, string> problems = [];

        /// <param name="play">Called with the path of a game that the player wants to play, after this is closed.</param>
        /// <param name="openFile">Has the player choose a story file of their own, after this is closed.</param>
        public FindGamesDialog(IfdbClient client, GameLibrary library, Action<string> play, Action openFile)
        {
            this.client = client;
            this.library = library;
            this.play = play;

            UITheme theme = Layout.Current.Theme;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            searchBox = new TextBox(200)
            {
                Prompt = "Find games",
                EnterAction = () => Search(),
            };

            searchRow = new HorizontalStack
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
                MatchAutoSize = true,
            };
            searchRow.Children.Add(new TextBlock("Find games:"));
            searchRow.Children.Add(searchBox);
            searchRow.Children.Add(new TextButton("Search", () => Search()) { ToolTip = "Search IFDB. Leave the box empty for the best rated games" });

            backButton = new TextButton("Back to the List", ShowList) { Visible = false };

            list = new FoundGameList
            {
                SelectAction = _ =>
                {
                    ShowSelected();
                    ShowGame();
                },
            };

            status = CreateLine(theme.SmallFont, theme.MutedText);
            status.VerticalAlignment = EVerticalAlignment.Center;

            moreButton = new TextButton("More", ShowMore) { ToolTip = "Get the next games", Enabled = false };

            HorizontalStack statusRow = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
            };
            statusRow.Children.Add(status);
            statusRow.Children.Add(moreButton);

            VerticalScrollBarWithArrows listBar = new();
            list.SetScrollBar(listBar.ScrollBar);

            found = new VerticalStack
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                Padding = new LayoutPadding(0, 0, 6, 0),
                ChildSpacing = 8,
            };
            found.Children.Add(CreateScrolling(list, listBar));
            found.Children.Add(statusRow);

            cover = new CoverView { DesiredWidth = CoverSize, DesiredHeight = CoverSize };

            title = CreateLine(theme.Font, theme.Text);
            author = CreateLine(theme.Font, theme.Text);
            genre = CreateLine(theme.SmallFont, theme.MutedText);
            rating = CreateLine(theme.SmallFont, theme.MutedText);

            VerticalStack facts = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Top,
                ChildSpacing = 4,
            };
            facts.Children.Add(title);
            facts.Children.Add(author);
            facts.Children.Add(genre);
            facts.Children.Add(rating);

            HorizontalStack heading = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 12,
            };
            heading.Children.Add(cover);
            heading.Children.Add(facts);

            description = new ConsoleView
            {
                TextFont = Layout.Current.GetFont("GameFont"),
                PausesForUnread = false,
                ScrollsByDragging = true,
                Margin = new LayoutPadding(6, 4),
            };

            VerticalScrollBarWithArrows descriptionBar = new();
            description.SetScrollBar(descriptionBar.ScrollBar);

            files = new DropDown<IfdbDownload>
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                SelectAction = ShowFile,
            };

            source = CreateLine(theme.SmallFont, theme.MutedText);
            note = CreateLine(theme.SmallFont, theme.MutedText);

            downloadButton = new TextButton("Download", DownloadOrPlay)
            {
                Primary = true,
                ToolTip = $"Download to {library.Folder}, or play it from there",
            };

            // the other button is at the right edge, so that it stays where it is when this one's text changes
            buttons = new HorizontalStack
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 8,
                MatchAutoSize = true,
            };
            buttons.Children.Add(downloadButton);
            buttons.Children.Add(new UIElement { HorizontalAlignment = EHorizontalAlignment.Stretch });
            buttons.Children.Add(new TextButton("View on IFDB", ViewPage) { ToolTip = "Open the game's page, with reviews and more, in your browser" });

            details = new VerticalStack
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                Padding = new LayoutPadding(6, 0, 0, 0),
                ChildSpacing = 8,
                Visible = false,
            };
            details.Children.Add(heading);
            details.Children.Add(CreateScrolling(description, descriptionBar));
            details.Children.Add(files);
            details.Children.Add(source);
            details.Children.Add(buttons);
            details.Children.Add(note);

            // the divider stays while there are no details
            right = new Dock();
            right.Children.Add(details);

            contents = new VerticalStack
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
                ChildSpacing = 10,
            };
            contents.Children.Add(searchRow);
            contents.Children.Add(backButton);

            split = new HorizontalSplitPanel(found, right)
            {
                DefaultShare = ListShare,
                MinFirstSize = 220,
                MinSecondSize = 320,
            };
            contents.Children.Add(split);

            SetContents(contents);

            AddInput(new DialogInput { Text = "Open a File...", CloseOnInput = true, Action = openFile });
            AddInput(new DialogInput { Text = "Close", IsCancel = true, Action = Exit });
        }

        public override void Opened()
        {
            base.Opened();

            Arrange();

            Search();

            // there, a tap on it opens the system's keyboard
            if (!OperatingSystem.IsAndroid())
            {
                searchBox.Focus();
            }
        }

        /// <summary>Fits everything to the window's width, and height, if they have changed much, as when a phone is turned.</summary>
        private void Arrange()
        {
            bool isNarrowNow = Layout.Current.Bounds.Width < MinWidthForBoth;
            bool isLowNow = Layout.Current.Bounds.Height < MinUsualHeight;

            if (isNarrowNow == isNarrow && isLowNow == isLow)
            {
                return;
            }

            isNarrow = isNarrowNow;
            isLow = isLowNow;

            float coverSize = isLow ? LowCoverSize : isNarrowNow ? NarrowCoverSize : CoverSize;

            Margin = new LayoutPadding(isNarrowNow || isLow ? NarrowMargins : Margins);
            cover.DesiredWidth = coverSize;
            cover.DesiredHeight = coverSize;

            ShowSides();
        }

        /// <summary>Shows the selected game, where there's only room for that or the list.</summary>
        private void ShowGame()
        {
            isGameShown = true;

            ShowSides();
        }

        private void ShowList()
        {
            isGameShown = false;

            ShowSides();
        }

        private void ShowSides()
        {
            bool isOnlyGame = isNarrow == true && isGameShown;

            searchRow.Visible = !isOnlyGame;
            backButton.Visible = isOnlyGame;
            found.Visible = !isOnlyGame;
            right.Visible = isNarrow != true || isGameShown;

            Layout.Current.UpdateLayout();
        }

        public override void Exit()
        {
            closing.Cancel();
            searching.Cancel();
            selecting.Cancel();

            base.Exit();
        }

        public override void HandleInput(InputManager inputManager)
        {
            Arrange();

            // first back to the list, then out
            if (isNarrow == true && isGameShown && inputManager.WasPressed("Cancel"))
            {
                ShowList();

                return;
            }

            // the search box gives up the focus as it takes Enter
            bool isTyping = Layout.Current.FocusedElement != null;

            base.HandleInput(inputManager);

            // the system's keyboard, which has no Enter for the box
            if (OperatingSystem.IsAndroid() && searchBox.GetText() != words)
            {
                Search();
            }

            TakeResults();

            if (isTyping)
            {
                return;
            }

            if (inputManager.WasPressed("NavDown"))
            {
                MoveSelection(1);
            }
            else if (inputManager.WasPressed("NavUp"))
            {
                MoveSelection(-1);
            }
            else if (inputManager.WasPressed("Confirm") && details.Visible && downloadButton.Enabled)
            {
                DownloadOrPlay();
            }
        }

        private void MoveSelection(int step)
        {
            int item = Math.Clamp(list.LastSelectedItem + step, 0, Math.Max(0, list.ItemCount - 1));

            if (item < list.ItemCount && item != list.LastSelectedItem)
            {
                list.SelectItem(item);
            }
        }

        /// <summary>Shows what has arrived from the network.</summary>
        private void TakeResults()
        {
            if (search is { IsCompleted: true })
            {
                Task<IfdbPage> ended = search;

                search = null;

                ShowFound(ended);
            }

            if (loading is { IsCompleted: true })
            {
                Task<IfdbDetails> ended = loading;

                loading = null;

                ShowDetails(ended);
            }

            if (coverLoading is { IsCompleted: true })
            {
                // without one if it can't be had
                cover.Image = coverLoading.IsCompletedSuccessfully ? coverLoading.Result : null;

                coverLoading = null;
            }

            if (downloading is { IsCompleted: true })
            {
                Uri address = downloadingFile!.Address;

                if (downloading.IsCompletedSuccessfully)
                {
                    paths[address] = downloading.Result;
                }
                else
                {
                    problems[address] = ProblemOf(downloading);
                }

                downloading = null;
                downloadingFile = null;

                ShowFile();
            }
        }

        private static string ProblemOf(Task task) => task.Exception?.InnerException?.Message ?? "It was stopped.";

        private static FittedTextBlock CreateLine(UIFont font, UIColor color) => new()
        {
            HorizontalAlignment = EHorizontalAlignment.Stretch,
            RequestTextWidth = false,
            TextFont = font,
            TextColor = color,
        };

        /// <summary>A box around something that scrolls, with its scroll bar.</summary>
        private static Frame CreateScrolling(UIElement content, UIElement scrollBar)
        {
            HorizontalStack row = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
            row.Children.Add(content);
            row.Children.Add(scrollBar);

            return new Frame(row)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };
        }

        /// <summary>Starts a new search, for what's in the box.</summary>
        private void Search()
        {
            words = searchBox.GetText();
            page = 0;

            list.Clear();

            HideDetails();

            ShowMore();
        }

        /// <summary>Gets the next page of what's being searched for.</summary>
        private void ShowMore()
        {
            searching.Cancel();
            searching = new CancellationTokenSource();

            CancellationToken cancellationToken = searching.Token;
            string searchedWords = words;
            int nextPage = page + 1;

            search = Task.Run(() => client.SearchAsync(searchedWords, nextPage, cancellationToken));

            moreButton.Enabled = false;

            ShowStatus("Searching...", isWarning: false);
        }

        private void ShowFound(Task<IfdbPage> ended)
        {
            if (!ended.IsCompletedSuccessfully)
            {
                // "More" and "Search" both try again
                moreButton.Enabled = page > 0;

                ShowStatus(ProblemOf(ended), isWarning: true);

                return;
            }

            page++;

            list.Add(ended.Result.Games);

            moreButton.Enabled = ended.Result.HasMore;

            ShowStatus(list.ItemCount switch
            {
                0 => "No games found.",
                1 => "1 game",
                int count => $"{count} games" + (ended.Result.HasMore ? " so far" : ""),
            }, isWarning: false);
        }

        private void ShowStatus(string text, bool isWarning) => ShowLine(status, text, isWarning);

        private static void ShowLine(FittedTextBlock line, string text, bool isWarning)
        {
            UITheme theme = Layout.Current.Theme;

            line.Text = text;
            line.TextColor = isWarning ? theme.Warning : theme.MutedText;
        }

        private void HideDetails()
        {
            StopLoading();

            shown = null;
            details.Visible = false;

            Layout.Current.UpdateLayout();
        }

        private void StopLoading()
        {
            selecting.Cancel();
            selecting = new CancellationTokenSource();

            loading = null;
            coverLoading = null;
        }

        /// <summary>Shows what's known of the selected game, and gets the rest.</summary>
        private void ShowSelected()
        {
            if (list.Selected is not IfdbGame game || game == shown)
            {
                return;
            }

            StopLoading();

            shown = game;

            title.Text = game.Title;
            author.Text = string.Join(", ", new[] { game.Author, game.Year }.Where(text => text.Length > 0));
            genre.Text = "";
            rating.Text = FoundGameList.RatingOf(game);

            cover.Image = null;
            cover.Visible = game.CoverAddress != null;

            files.SetItems([]);
            files.Visible = false;
            source.Text = "";
            SetDownloadText("Download");
            downloadButton.Enabled = false;

            ShowLine(note, "", isWarning: false);

            details.Visible = true;

            // before the text, which is wrapped to the width it has
            Layout.Current.UpdateLayout();

            ShowDescription("Loading...");

            CancellationToken cancellationToken = selecting.Token;

            loading = Task.Run(async () =>
            {
                await Task.Delay(SelectDelay, cancellationToken);

                return await client.GetDetailsAsync(game, cancellationToken);
            });

            if (game.CoverAddress != null)
            {
                coverLoading = Task.Run(() => LoadCoverAsync(game, cancellationToken));
            }
        }

        private async Task<UIImage?> LoadCoverAsync(IfdbGame game, CancellationToken cancellationToken)
        {
            await Task.Delay(SelectDelay, cancellationToken);

            byte[]? file = await client.GetCoverAsync(game, cancellationToken);

            // any thread can make one
            return file == null ? null : new UIImage(new MemoryStream(file));
        }

        private void ShowDetails(Task<IfdbDetails> ended)
        {
            if (!ended.IsCompletedSuccessfully)
            {
                ShowDescription("");

                ShowLine(note, ProblemOf(ended), isWarning: true);

                // selecting it again tries again
                shown = null;

                return;
            }

            IfdbDetails found = ended.Result;

            genre.Text = found.Genre;

            files.SetItems(found.Downloads.Select(download => (NameOf(download), download)));
            files.Visible = found.Downloads.Count > 1;

            Layout.Current.UpdateLayout();

            ShowDescription(found.Description.Length > 0 ? found.Description : "There's no description.");

            if (found.Problem != null)
            {
                ShowLine(note, found.Problem, isWarning: true);

                return;
            }

            ShowFile();
        }

        private void ShowDescription(string text)
        {
            description.Clear();
            description.AddText(text, Layout.Current.Theme.Text);

            // it follows its end otherwise
            description.SetScrollPercent(0);
        }

        // the titles are often alike
        private static string NameOf(IfdbDownload download) => download.Title.Length > 0 && download.Title.Contains(download.FileName, StringComparison.OrdinalIgnoreCase)
            ? download.Title
            : $"{download.FileName} - {download.Title}";

        /// <summary>The file to download, or null if there's none (yet).</summary>
        private IfdbDownload? SelectedFile => files.SelectedIndex >= 0 && files.SelectedIndex < files.Count ? files.Value : null;

        /// <summary>Shows where the chosen file comes from, and what can be done with it now.</summary>
        private void ShowFile()
        {
            if (SelectedFile is not IfdbDownload file)
            {
                return;
            }

            string about = file.Description.Length > 0 ? $". {file.Description.ReplaceLineEndings(" ")}" : "";

            source.Text = $"{file.FileName}, from {file.Address.Host}{about}";

            bool isThere = paths.TryGetValue(file.Address, out IReadOnlyList<string>? stories);

            SetDownloadText(isThere ? "Play" : downloadingFile == file ? "Downloading..." : "Download");
            downloadButton.Enabled = isThere || downloading == null;

            if (isThere)
            {
                ShowLine(note, $"It is in your games folder, as {string.Join(" and ", stories!.Take(2).Select(library.NameOf))}{(stories!.Count > 2 ? " and others" : "")}.", isWarning: false);
            }
            else if (problems.TryGetValue(file.Address, out string? problem))
            {
                ShowLine(note, $"The download failed. {problem}", isWarning: true);
            }
            else
            {
                ShowLine(note, DefaultNote, isWarning: false);
            }
        }

        /// <summary>Changes the button's text, and lays out its row, as the button's size changes with it.</summary>
        private void SetDownloadText(string text)
        {
            if (text == downloadButton.Text)
            {
                return;
            }

            downloadButton.Text = text;

            buttons.UpdateContentLayout();
            buttons.InvalidateVisual();
        }

        private void DownloadOrPlay()
        {
            if (SelectedFile is not IfdbDownload file)
            {
                return;
            }

            if (paths.TryGetValue(file.Address, out IReadOnlyList<string>? stories))
            {
                Play(stories);

                return;
            }

            // there are details, so there's a game
            IfdbGame game = shown!;

            if (downloading != null)
            {
                return;
            }

            problems.Remove(file.Address);

            downloadingFile = file;
            downloading = Task.Run(() => client.DownloadAsync(game, file, library, closing.Token));

            ShowFile();
        }

        /// <summary>Plays the game, after asking which one if there are several.</summary>
        private void Play(IReadOnlyList<string> stories)
        {
            if (stories.Count == 1)
            {
                Start(stories[0]);

                return;
            }

            DropDown<string> choice = new() { DesiredWidth = StoryListWidth };

            choice.SetItems(stories.Select(path => (Path.GetFileName(path), path)));

            HorizontalStack row = new() { ChildSpacing = 8 };
            row.Children.Add(new TextBlock("Game to play:"));
            row.Children.Add(choice);

            Layout.Current.ShowPopup(new InputDialog(row,
                new DialogInput { Text = "Play", CloseOnInput = true, IsPrimary = true, Action = () => Start(choice.Value) },
                new DialogInput { Text = "Cancel", CloseOnInput = true, IsCancel = true }));
        }

        private void Start(string storyPath)
        {
            Exit();

            play(storyPath);
        }

        private void ViewPage()
        {
            if (list.Selected is IfdbGame game)
            {
                Layout.Current.OpenExternal(game.PageAddress);
            }
        }
    }
}
