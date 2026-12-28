using Android.App;
using Android.Content;
using ZorkML.Remote;
using AndroidString = Android.Resource.String;

namespace ZorkML.Android
{
    /// <summary>Asks which of several servers to connect to. One of Android's own dialogs, as they work with a remote control.</summary>
    public static class ServerDialog
    {
        /// <param name="choose">Called with the one that's chosen, if any is.</param>
        public static AlertDialog Show(Context context, IReadOnlyList<FoundServer> servers, Action<FoundServer> choose)
        {
            string[] names = [.. servers.Select(server => $"{server.Game}, on {server.PC} ({server.Address})")];

            return new AlertDialog.Builder(context)
                .SetTitle("Which game?")!
                .SetItems(names, (_, e) => choose(servers[e.Which]))!
                .SetNegativeButton(AndroidString.Cancel, (_, _) => { })!
                .Show()!;
        }
    }
}
