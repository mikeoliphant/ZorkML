using UILayout;
using ZorkML.Remote;

namespace ZorkML.UI
{
    /// <summary>What to tell the player while there's no connection.</summary>
    public static class ConnectionProblem
    {
        /// <param name="address">The PC's address, or nothing if it isn't known yet.</param>
        public static (string Text, UIColor Color) Describe(VoiceClient client, string address)
        {
            UITheme theme = Layout.Current.Theme;

            if (client.Problem.Length > 0)
            {
                return ($"{client.Problem}. Trying again...", theme.Warning);
            }

            return (address.Length > 0 ? "Connecting..." : "Looking for your PC...", theme.MutedText);
        }
    }
}
