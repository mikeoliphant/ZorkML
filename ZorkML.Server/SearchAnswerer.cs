using System.Net;
using System.Net.Sockets;
using ZorkML.Remote;

namespace ZorkML.Server
{
    /// <summary>Answers apps on the local network that look for a server (<see cref="ServerSearch"/>), until it's disposed.</summary>
    public class SearchAnswerer : IDisposable
    {
        private readonly UdpClient client = new(AddressFamily.InterNetwork);
        private readonly byte[] answer;

        /// <param name="port">Where the server takes connections.</param>
        /// <param name="game">The name of the game it plays.</param>
        public SearchAnswerer(int port, string game)
        {
            answer = ServerSearch.WriteAnswer($"{Guid.NewGuid():N}", port, Environment.MachineName, game);

            try
            {
                // several servers on one PC, each with a port of its own, all listen here
                client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                client.Client.Bind(new IPEndPoint(IPAddress.Any, VoiceProtocol.DefaultPort));
            }
            catch (SocketException ex)
            {
                Console.WriteLine($"The app can't find this PC by itself, so enter the address there. {ex.Message}");

                return;
            }

            _ = AnswerAsync();
        }

        private async Task AnswerAsync()
        {
            while (true)
            {
                try
                {
                    UdpReceiveResult message = await client.ReceiveAsync();

                    if (ServerSearch.IsQuestion(message.Buffer))
                    {
                        await client.SendAsync(answer, message.RemoteEndPoint);
                    }
                }
                catch (SocketException)
                {
                    // whoever asked is gone already
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        public void Dispose() => client.Dispose();
    }
}
