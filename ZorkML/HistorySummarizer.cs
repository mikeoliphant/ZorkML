using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;

namespace ZorkML
{
    /// <summary>
    /// Has the model tell the oldest part of a game's history as a short story, to take that part's place.
    /// </summary>
    public class HistorySummarizer
    {
        private const string Instructions = """
            A text adventure game is a story about the player and what they do. You get the oldest part of the game's transcript: lines starting with ">" are the player's commands, followed by the game's reply.

            Write a concise telling of that story so far, in the order it happened, to the player ("you"). Someone who only reads your telling should be able to carry on with the adventure. Only tell what the transcript says; never guess or add anything. Leave out what you're carrying: that's known. At most 500 words.

            After the story, add a list with the heading "Exact words:". It has one line for each sign, note or inscription you read and each hint that a person or creature gave you: where it was or who said it, and the words exactly as the transcript has them, in quotes.
            """;

        private readonly IChatClient chatClient;
        private readonly ChatOptions options;

        /// <param name="contextSize">The model's context window in tokens. The same as for other requests, or Ollama loads the
        /// model anew.</param>
        public HistorySummarizer(IChatClient chatClient, int contextSize)
        {
            this.chatClient = chatClient;

            options = new ChatOptions
            {
                Temperature = 0.2f,
                MaxOutputTokens = 2000,
                Reasoning = new ReasoningOptions { Effort = ReasoningEffort.None },
            };
            options.AddOllamaOption(OllamaOption.NumCtx, contextSize);
        }

        /// <summary>
        /// Tells the story of some exchanges. Null if the model had nothing to say.
        /// </summary>
        /// <param name="earlier">The summary of what came before them, which the new one replaces. Null if there's none.</param>
        public async Task<string?> SummarizeAsync(string? earlier, IEnumerable<ChatMessage> messages,
            CancellationToken cancellationToken)
        {
            StringBuilder transcript = new();

            if (earlier != null)
            {
                transcript.Append($"(The story up to here, as told before, with its exact words:)\n{earlier}\n\n")
                          .Append("(What happened next:)\n");
            }

            foreach (ChatMessage message in messages)
            {
                string text = message.Role == ChatRole.Assistant ? DescribeAnswer(message.Text) : message.Text;

                if (text.Length > 0)
                {
                    transcript.Append(text).Append("\n\n");
                }
            }

            transcript.Append("(End of the transcript. Now write.)");

            ChatResponse response = await chatClient.GetResponseAsync(
                [new(ChatRole.System, Instructions), new(ChatRole.User, transcript.ToString())], options, cancellationToken);

            string story = response.Text.Trim();

            return story.Length > 0 ? story : null;
        }

        /// <summary>
        /// What the model said to the player, out of the JSON it answers with. Empty if it said nothing.
        /// </summary>
        private static string DescribeAnswer(string answer)
        {
            string text = answer;

            try
            {
                using JsonDocument json = JsonDocument.Parse(answer);

                text = json.RootElement.GetProperty("text").GetString() ?? "";
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // not the JSON asked for: the player got to see it as it is
            }

            return text.Length > 0 ? $"[assistant: {text}]" : "";
        }
    }
}
