using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace ZorkML.LanguageModel
{
    /// <summary>
    /// Asks the model that a <see cref="LlamaServer"/> runs. Only a part of what there is: text, answered in one piece, with a limit
    /// on its length and a JSON schema for it.
    /// </summary>
    public class LlamaChatClient(LlamaServer server) : IChatClient
    {
        // reading a long history can take a minute, and more without a graphics card
        private readonly HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };

        private volatile bool isDisposed;

        /// <exception cref="LanguageModelException">The model can't be used, or failed.</exception>
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            LlamaServer.Connection connection = await server.EnsureReadyAsync(cancellationToken);

            using HttpRequestMessage request = new(HttpMethod.Post, new Uri(connection.Address, "/v1/chat/completions"))
            {
                Content = JsonContent.Create(CreateBody(messages, options)),
            };

            connection.Authorize(request);

            try
            {
                using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);

                JsonNode? answer = await response.Content.ReadFromJsonAsync<JsonNode>(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    throw new LanguageModelException($"The language model failed: {answer?["error"]?["message"] ?? response.ReasonPhrase}");
                }

                string text = (string?)answer?["choices"]?[0]?["message"]?["content"] ?? "";

                return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException && !isDisposed)
            {
                // the next request starts it again
                throw new LanguageModelException("The language model stopped before it had answered. You can try again.", ex);
            }
        }

        private static JsonObject CreateBody(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            JsonObject body = new()
            {
                ["messages"] = new JsonArray([.. messages.Select(message => new JsonObject
                {
                    ["role"] = message.Role.Value,
                    ["content"] = message.Text,
                })]),
            };

            if (options?.Temperature is float temperature)
            {
                body["temperature"] = temperature;
            }

            if (options?.MaxOutputTokens is int maxTokens)
            {
                body["max_tokens"] = maxTokens;
            }

            if (options?.ResponseFormat is ChatResponseFormatJson { Schema: JsonElement schema } format)
            {
                body["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = format.SchemaName ?? "answer",
                        ["strict"] = true,
                        ["schema"] = JsonNode.Parse(schema.GetRawText()),
                    },
                };
            }

            return body;
        }

        /// <summary>Not a stream: the answer comes in one piece.</summary>
        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);

            foreach (ChatResponseUpdate update in response.ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) =>
            serviceKey == null && serviceType.IsInstanceOfType(this) ? this : null;

        /// <summary>Drops what's being asked.</summary>
        public void Dispose()
        {
            isDisposed = true;

            client.Dispose();
        }
    }
}
