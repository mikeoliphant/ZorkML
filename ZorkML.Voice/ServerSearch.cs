using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

// Shared with the phone app, which compiles this file too.
namespace ZorkML.Voice
{
    /// <summary>A server that answered a search.</summary>
    /// <param name="Id">Its own for each run, as a PC on two networks answers from both.</param>
    /// <param name="Version">Its <see cref="VoiceProtocol.Version"/>.</param>
    /// <param name="Address">Its address, with ":" and the port if it isn't the usual one.</param>
    /// <param name="PC">The PC's name.</param>
    /// <param name="Game">The name of the game it plays.</param>
    public record FoundServer(string Id, string Version, string Address, string PC, string Game);

    /// <summary>
    /// Finds servers on the local network. The question goes to every device there, as UDP to
    /// <see cref="VoiceProtocol.DefaultPort"/>, also if the server itself uses another port; each server answers whoever asked.
    /// </summary>
    public static class ServerSearch
    {
        private const string Question = "ZorkML?";
        private const string AnswerStart = "ZorkML!";

        // the question can get lost, more so on Wi-Fi, so it's asked again
        private static readonly TimeSpan[] AskTimes = [TimeSpan.Zero, TimeSpan.FromMilliseconds(400)];
        private static readonly TimeSpan SearchTime = TimeSpan.FromSeconds(1);

        /// <summary>The servers that answer within a second.</summary>
        /// <exception cref="OperationCanceledException">It was cancelled.</exception>
        public static async Task<IReadOnlyList<FoundServer>> FindAsync(CancellationToken cancellationToken = default)
        {
            using UdpClient client = new(new IPEndPoint(IPAddress.Any, 0)) { EnableBroadcast = true };
            using CancellationTokenSource ending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            ending.CancelAfter(SearchTime);

            Task asking = AskAsync(client, ending.Token);
            Dictionary<string, FoundServer> found = [];

            while (!ending.IsCancellationRequested)
            {
                try
                {
                    UdpReceiveResult answer = await client.ReceiveAsync(ending.Token);

                    if (ReadAnswer(answer.Buffer, answer.RemoteEndPoint.Address) is FoundServer server)
                    {
                        found.TryAdd(server.Id, server);
                    }
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException)
                {
                    // time is up, or Windows says that a question couldn't be delivered somewhere
                }
            }

            await asking;

            cancellationToken.ThrowIfCancellationRequested();

            return [.. found.Values.OrderBy(server => server.PC).ThenBy(server => server.Address)];
        }

        public static bool IsQuestion(byte[] message) => Encoding.UTF8.GetString(message) == Question;

        /// <summary>What a server answers.</summary>
        /// <param name="port">Where it takes connections.</param>
        public static byte[] WriteAnswer(string id, int port, string pc, string game) =>
            Encoding.UTF8.GetBytes(string.Join('\n', AnswerStart, id, VoiceProtocol.Version, port, pc, game));

        /// <summary>The server that sent a message, or null if it isn't an answer.</summary>
        private static FoundServer? ReadAnswer(byte[] message, IPAddress from)
        {
            if (Encoding.UTF8.GetString(message).Split('\n') is not [AnswerStart, string id, string version, string portText, string pc, string game] ||
                !int.TryParse(portText, out int port))
            {
                return null;
            }

            string address = port == VoiceProtocol.DefaultPort ? $"{from}" : $"{from}:{port}";

            return new FoundServer(id, version, address, pc, game);
        }

        private static async Task AskAsync(UdpClient client, CancellationToken cancellationToken)
        {
            byte[] question = Encoding.UTF8.GetBytes(Question);
            IPAddress[] everyone = [.. BroadcastAddresses()];
            TimeSpan last = TimeSpan.Zero;

            foreach (TimeSpan time in AskTimes)
            {
                try
                {
                    await Task.Delay(time - last, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                last = time;

                foreach (IPAddress address in everyone)
                {
                    try
                    {
                        await client.SendAsync(question, new IPEndPoint(address, VoiceProtocol.DefaultPort), cancellationToken);
                    }
                    catch (Exception ex) when (ex is SocketException or OperationCanceledException)
                    {
                        // no way to that network, or no network at all
                    }
                }
            }
        }

        /// <summary>
        /// The addresses that reach every device on a network: the general one, which only goes out to one network, and that of
        /// each network this device is on.
        /// </summary>
        private static HashSet<IPAddress> BroadcastAddresses()
        {
            HashSet<IPAddress> addresses = [IPAddress.Broadcast];

            try
            {
                foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    {
                        continue;
                    }

                    foreach (UnicastIPAddressInformation own in network.GetIPProperties().UnicastAddresses)
                    {
                        if (own.Address.AddressFamily == AddressFamily.InterNetwork)
                        {
                            addresses.Add(BroadcastAddress(own.Address, own.PrefixLength));
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Some versions of Android don't tell, each in its own way. The general one is left.
            }

            return addresses;
        }

        private static IPAddress BroadcastAddress(IPAddress address, int prefixLength)
        {
            byte[] bytes = address.GetAddressBytes();

            for (int bit = prefixLength; bit < 32; bit++)
            {
                bytes[bit / 8] |= (byte)(0x80 >> (bit % 8));
            }

            return new IPAddress(bytes);
        }
    }
}
