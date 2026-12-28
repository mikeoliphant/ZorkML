using ZorkML.Remote;

namespace ZorkML.Server
{
    /// <summary>
    /// What clients that only show the game have to show: its latest text, and the map. There can be any number of them, also
    /// none, and they can come at any time.
    /// </summary>
    public class Displays
    {
        // for a client that connects during the game: a few screens full
        private const int MaxRecentTexts = 100;

        // how long they get for the last of the text when the game ends
        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(2);

        private readonly Lock displaysLock = new();
        private readonly List<DisplayLink> links = [];
        private readonly Queue<(VoiceText Kind, ZText Text)> recentTexts = new();
        private byte[] map = MapMessage.Write(MapSnapshot.Empty);
        private VoiceState state = VoiceState.NoPhone;
        private string upperWindow = "";

        /// <summary>A client has connected: it gets all there is to show, now and from then on.</summary>
        public void Add(VoiceConnection connection)
        {
            DisplayLink link = new(connection);

            lock (displaysLock)
            {
                link.Clear();

                foreach ((VoiceText kind, ZText text) in recentTexts)
                {
                    link.Show(kind, text);
                }

                link.ShowUpperWindow(upperWindow);
                link.ShowState(state);
                link.ShowMap(map);

                links.Add(link);
            }

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} A display has connected.");

            _ = RemoveWhenGoneAsync(link);
        }

        public void Show(VoiceText kind, ZText text)
        {
            lock (displaysLock)
            {
                recentTexts.Enqueue((kind, text));

                if (recentTexts.Count > MaxRecentTexts)
                {
                    recentTexts.Dequeue();
                }

                foreach (DisplayLink link in links)
                {
                    link.Show(kind, text);
                }
            }
        }

        /// <summary>Shows the lines at the top of the game's screen, if they're any different.</summary>
        public void ShowUpperWindow(string lines)
        {
            lock (displaysLock)
            {
                if (lines == upperWindow)
                {
                    return;
                }

                upperWindow = lines;

                foreach (DisplayLink link in links)
                {
                    link.ShowUpperWindow(lines);
                }
            }
        }

        /// <summary>Shows whether the player can say something now, if that has changed.</summary>
        public void ShowState(VoiceState newState)
        {
            lock (displaysLock)
            {
                if (newState == state)
                {
                    return;
                }

                state = newState;

                foreach (DisplayLink link in links)
                {
                    link.ShowState(newState);
                }
            }
        }

        /// <summary>Shows a new state of the map, if it's any different.</summary>
        public void ShowMap(MapSnapshot snapshot)
        {
            byte[] newMap = MapMessage.Write(snapshot);

            lock (displaysLock)
            {
                if (newMap.AsSpan().SequenceEqual(map))
                {
                    return;
                }

                map = newMap;

                foreach (DisplayLink link in links)
                {
                    link.ShowMap(newMap);
                }
            }
        }

        /// <summary>Disconnects them all, after what they still have to show.</summary>
        public async Task CloseAsync()
        {
            DisplayLink[] closing;

            lock (displaysLock)
            {
                closing = [.. links];
            }

            foreach (DisplayLink link in closing)
            {
                link.Complete();
            }

            await Task.WhenAny(Task.WhenAll(closing.Select(link => link.Finished)), Task.Delay(MaxWait));
        }

        private async Task RemoveWhenGoneAsync(DisplayLink link)
        {
            await link.Finished;

            lock (displaysLock)
            {
                links.Remove(link);
            }

            Console.WriteLine($"{DateTime.Now:HH:mm:ss} A display is gone.");
        }
    }
}
