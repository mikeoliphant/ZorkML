using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// What the phone's screens have in common: the bar at the top, the game's status line, and the map and the story so far under
    /// it. The map is above the story, or beside it when the phone is held sideways. It makes room for the keyboard, and the
    /// player can hide it.
    /// </summary>
    public abstract class StoryScreen : VerticalStack
    {
        // the strip between the map and the story, to drag with a finger
        private const float DividerSize = 24;

        // the map's part of the height, or of the width
        private const float MapShareAbove = 0.35f;
        private const float MapShareBeside = 0.45f;

        private readonly Func<bool, float?> getMapShare;
        private readonly Action<bool, float?> setMapShare;
        private readonly UpperWindowView upperWindow;

        private SplitPanel split;
        private bool isMapBeside;
        private bool isMapWanted = true;
        private bool isKeyboardOpen;

        /// <param name="getMapShare">How much of the room the player gave the map, or null if they left it: beside the story (true),
        /// or above it.</param>
        /// <param name="setMapShare">Remembers that.</param>
        /// <param name="isTypedInto">Whether the player types at a prompt in the text, and not into a text box of the app's.</param>
        protected StoryScreen(GameBar bar, GameColors colors, bool isTypedInto, Func<bool, float?> getMapShare, Action<bool, float?> setMapShare)
        {
            this.getMapShare = getMapShare;
            this.setMapShare = setMapShare;

            Bar = bar;

            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            BackgroundColor = theme.Background;
            Padding = new LayoutPadding(12);
            ChildSpacing = 8;

            StoryConsole = new ConsoleView
            {
                ScrollsByDragging = true,
                TextFont = layout.GetFont("GameFont"),
                TapAction = TapText,
            };

            Story = new GameText(StoryConsole, colors);

            if (isTypedInto)
            {
                Prompt = new PromptLine(StoryConsole)
                {
                    CanType = () => CanType,
                    WantsKey = () => WantsKey,
                    SendLine = SendLine,
                    SendKey = SendKey,
                };
            }
            else
            {
                StoryConsole.PauseText = "Tap or swipe to continue";
            }

            Map = new MapView { BackgroundColor = theme.Background };

            // the game's status line; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"), layout.GetFont("SmallMonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Padding = new LayoutPadding(8, 4),
                BackgroundColor = theme.Surface,
                Visible = false,
            };

            split = CreateSplit();

            Children.Add(bar);
            Children.Add(upperWindow);
            Children.Add(split);
        }

        public GameBar Bar { get; }

        protected ConsoleView StoryConsole { get; }

        /// <summary>What's shown in the <see cref="StoryConsole"/>.</summary>
        protected GameText Story { get; }

        protected MapView Map { get; }

        /// <summary>Where the player types, or null if that's not in the text.</summary>
        protected PromptLine? Prompt { get; }

        /// <summary>Whether the game takes anything now. This and the next three are for the <see cref="Prompt"/>.</summary>
        protected abstract bool CanType { get; }

        /// <summary>Whether it wants a single key, and not a line.</summary>
        protected abstract bool WantsKey { get; }

        protected abstract void SendLine(string line);

        protected abstract void SendKey(string key);

        /// <summary>Called when the player taps the text, unless that was to go on with it.</summary>
        public Action? TextTapped { get; set; }

        /// <summary>Goes on with the text, if it waits for the player to read it.</summary>
        /// <returns>Whether it did.</returns>
        public bool ContinueText()
        {
            if (!StoryConsole.IsPaused)
            {
                return false;
            }

            StoryConsole.Continue();

            return true;
        }

        /// <summary>To be called when the player answers what's there: it has been read.</summary>
        public void MarkRead() => StoryConsole.MarkRead();

        private void TapText()
        {
            if (!ContinueText() && Prompt?.Click() != true)
            {
                TextTapped?.Invoke();
            }
        }

        /// <summary>Shows the map or not, as the player wants it, but never with the keyboard: there's no room for both.</summary>
        public void ArrangeMap(bool isMapWanted, bool isKeyboardOpen)
        {
            this.isMapWanted = isMapWanted;
            this.isKeyboardOpen = isKeyboardOpen;

            bool isShown = isMapWanted && !isKeyboardOpen;

            Bar.IsMapOn = isShown;

            if (Map.Visible == isShown)
            {
                return;
            }

            Map.Visible = isShown;

            split.UpdateContentLayout();
            split.InvalidateVisual();
        }

        private SplitPanel CreateSplit()
        {
            // reading goes from left to right, and from the map to the story below it
            SplitPanel panel = isMapBeside ? new HorizontalSplitPanel(StoryConsole, Map) : new VerticalSplitPanel(Map, StoryConsole);
            bool isBeside = isMapBeside;

            // the panel counts from the left, where the story is
            float? toPanel(float? share) => isBeside ? 1 - share : share;

            panel.DividerSize = DividerSize;
            panel.DefaultShare = toPanel(isBeside ? MapShareBeside : MapShareAbove);
            panel.Share = toPanel(getMapShare(isBeside));
            panel.ShareChanged = () => setMapShare(isBeside, toPanel(panel.Share));

            return panel;
        }

        /// <summary>Puts the map where there's room for it, when the phone was turned.</summary>
        private void PlaceMap()
        {
            bool isWide = LayoutBounds.Width > LayoutBounds.Height;

            // the keyboard can make any screen wide
            if (isWide == isMapBeside || isKeyboardOpen)
            {
                return;
            }

            isMapBeside = isWide;

            int index = Children.IndexOf(split);

            split = CreateSplit();
            Children[index] = split;

            UpdateContentLayout();
            InvalidateVisual();
        }

        /// <summary>Shows the top of the game's screen.</summary>
        protected void ShowUpperWindow(string[] lines)
        {
            // a change in its height moves everything below it
            if (upperWindow.SetLines(lines))
            {
                UpdateContentLayout();
                InvalidateVisual();
            }
        }

        public override void HandleInput(InputManager inputManager)
        {
            Prompt?.HandleKeys(inputManager);

            base.HandleInput(inputManager);

            PlaceMap();
        }

        public override bool HandleTextInput(char c)
        {
            if (Prompt == null)
            {
                return base.HandleTextInput(c);
            }

            Prompt.HandleText(c);

            return true;
        }
    }
}
