using System.Diagnostics.CodeAnalysis;
using UILayout;

namespace ZorkML.UI
{
    /// <summary>
    /// What the screens with a game have in common: the bar at the top, the game's status line, and the map and the story so far under
    /// it. The map is beside the story, or above it when the screen is higher than wide. It makes room for the keyboard on the screen,
    /// and the player can hide it.
    /// </summary>
    /// <remarks>
    /// For a mouse, the story and the map have outlines, the story has a scroll bar, and its text can be selected. For a finger,
    /// everything to touch is bigger, and dragging scrolls.
    /// <para>For other colors, everything is made again but the story, the map and the prompt, which have what the player sees of the
    /// game (<see cref="ChangeColors"/>).</para>
    /// </remarks>
    public abstract class StoryScreen : VerticalStack
    {
        // the strip between the map and the story, to drag with a finger
        private const float TouchDividerSize = 24;

        // the map's part of the height, or of the width
        private const float MapShareAbove = 0.35f;
        private const float MapShareBeside = 0.4f;
        private const float TouchMapShareBeside = 0.45f;

        // a window can be made small
        private const float MinStoryWidth = 300;
        private const float MinStoryHeight = 150;
        private const float MinMapSize = 150;

        private readonly StoryOptions options;

        // made again for other colors
        private UpperWindowView upperWindow;
        private UIElement storyPanel;
        private UIElement mapPanel;
        private SplitPanel split;

        private bool isMapBeside;
        private bool isKeyboardOpen;

        protected StoryScreen(GameBar bar, GameColors colors, StoryOptions options)
        {
            this.options = options;

            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;

            StoryConsole = new ConsoleView
            {
                ScrollsByDragging = options.IsForTouch,
                SelectsText = !options.IsForTouch,
                TextFont = Layout.Current.GetFont("GameFont"),
                TapAction = TapText,
            };

            if (options.IsForTouch)
            {
                Padding = new LayoutPadding(12);
                ChildSpacing = 8;
            }
            else
            {
                // before the scroll bar
                StoryConsole.Margin = new LayoutPadding(0, 0, 8, 0);
            }

            Story = new GameText(StoryConsole, colors);

            if (options.IsTypedInto)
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

            Map = new MapView
            {
                HoldsToMove = options.IsForTouch,
                Zoom = options.MapZoom,
                ZoomChanged = options.SetMapZoom,
            };

            Build(bar);
        }

        public GameBar Bar { get; private set; }

        protected bool IsForTouch => options.IsForTouch;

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

        /// <summary>Adds a note from the app to the story.</summary>
        public void AddNote(string note) => Story.AddNote(note);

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

        /// <summary>Changes to other colors, which the theme has already. The story, the map and what's being typed stay.</summary>
        /// <param name="bar">A new one, in these colors.</param>
        public void ChangeColors(GameBar bar, GameColors colors)
        {
            Story.SetColors(colors);

            Build(bar);
            AddControls();

            UpdateContentLayout();
            InvalidateVisual();
        }

        /// <summary>Adds what else a screen has. It's called again for other colors; the first time, by the screen's constructor.</summary>
        protected virtual void AddControls()
        {
        }

        /// <summary>Makes everything but the story and the map, and puts those in it, in the theme's colors.</summary>
        [MemberNotNull(nameof(Bar), nameof(upperWindow), nameof(storyPanel), nameof(mapPanel), nameof(split))]
        private void Build(GameBar bar)
        {
            Layout layout = Layout.Current;
            UITheme theme = layout.Theme;

            Bar = bar;

            BackgroundColor = theme.Background;
            Map.BackgroundColor = theme.Background;

            // the game's status line and upper window, at the top as in any interpreter; hidden while there's none
            upperWindow = new UpperWindowView(layout.GetFont("MonoFont"), layout.GetFont("SmallMonoFont"))
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                Padding = new LayoutPadding(8, 4),
                BackgroundColor = theme.Surface,
                Visible = false,
            };

            storyPanel = IsForTouch ? StoryConsole : CreateStorySection();
            mapPanel = IsForTouch ? Map : CreateMapSection();

            split = CreateSplit();

            Children.Clear();
            Children.Add(bar);
            Children.Add(upperWindow);
            Children.Add(split);
        }

        private Section CreateStorySection()
        {
            HorizontalStack contents = new()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Stretch,
            };

            VerticalScrollBarWithArrows scrollBar = new();

            contents.Children.Add(StoryConsole);
            contents.Children.Add(scrollBar);

            StoryConsole.SetScrollBar(scrollBar.ScrollBar);

            return new Section(contents) { VerticalAlignment = EVerticalAlignment.Stretch };
        }

        // the map fills it, up to the outline
        private Section CreateMapSection() => new(Map)
        {
            VerticalAlignment = EVerticalAlignment.Stretch,
            ContentPadding = new LayoutPadding(2),
            Visible = Map.Visible,
        };

        /// <summary>Shows the map or not, as the player wants it, but never with the keyboard: there's no room for both.</summary>
        public void ArrangeMap(bool isMapWanted, bool isKeyboardOpen)
        {
            this.isKeyboardOpen = isKeyboardOpen;

            bool isShown = isMapWanted && !isKeyboardOpen;

            Bar.IsMapOn = isShown;

            if (Map.Visible == isShown)
            {
                return;
            }

            Map.Visible = isShown;
            mapPanel.Visible = isShown;

            split.UpdateContentLayout();
            split.InvalidateVisual();
        }

        private SplitPanel CreateSplit()
        {
            // reading goes from left to right, and from the map to the story below it
            SplitPanel panel = isMapBeside ? new HorizontalSplitPanel(storyPanel, mapPanel) : new VerticalSplitPanel(mapPanel, storyPanel);
            bool isBeside = isMapBeside;

            // the panel counts from the left, where the story is
            float? toPanel(float? share) => isBeside ? 1 - share : share;

            if (IsForTouch)
            {
                panel.DividerSize = TouchDividerSize;
                panel.DefaultShare = toPanel(isBeside ? TouchMapShareBeside : MapShareAbove);
            }
            else
            {
                panel.Margin = new LayoutPadding(8, 0, 8, 8);
                panel.DefaultShare = toPanel(isBeside ? MapShareBeside : MapShareAbove);
                panel.MinFirstSize = isBeside ? MinStoryWidth : MinMapSize;
                panel.MinSecondSize = isBeside ? MinMapSize : MinStoryHeight;
            }

            panel.Share = toPanel(options.GetMapShare(isBeside));
            panel.ShareChanged = () => options.SetMapShare(isBeside, toPanel(panel.Share));

            return panel;
        }

        /// <summary>Puts the map where there's room for it, when the phone was turned or the window has another size.</summary>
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
