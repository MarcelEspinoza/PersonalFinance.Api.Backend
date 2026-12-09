using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PersonalFinance.Api.Features.Chat
{
    /// <summary>
    /// Lets the services keep speaking the Anthropic Messages format while the request goes to
    /// Gemini's OpenAI-compatible endpoint. Only requests marked by
    /// <see cref="AnthropicMessages.CreateRequest"/> are translated; the rest pass through unchanged.
    /// Server tools such as Anthropic web search have no Gemini equivalent here, so those requests
    /// get a 400 answer that the callers already understand.
    /// </summary>
    public sealed class GeminiMessagesHandler : DelegatingHandler
    {
        public static readonly HttpRequestOptionsKey<bool> TranslateKey = new("TranslateAnthropicToGemini");

        internal const string ToolCallProperty = "gemini_tool_call";
        private const int ThinkingHeadroomTokens = 16000;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!request.Options.TryGetValue(TranslateKey, out var translate) || !translate || request.Content is null)
                return await base.SendAsync(request, ct);

            var anthropic = JsonNode.Parse(await request.Content.ReadAsStringAsync(ct))?.AsObject()
                ?? throw new InvalidOperationException("The AI request body is empty.");
            if (UsesServerTools(anthropic))
                return JsonResponse(HttpStatusCode.BadRequest, new JsonObject
                {
                    ["error"] = new JsonObject
                    {
                        ["message"] = "web_search is not available with Gemini in this application."
                    }
                });

            request.Content = new StringContent(ToChatCompletion(anthropic).ToJsonString(), Encoding.UTF8, "application/json");
            var response = await base.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return response;

            using (response)
            {
                var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct))?.AsObject()
                    ?? throw new JsonException("Gemini returned an empty body.");
                return JsonResponse(HttpStatusCode.OK, ToAnthropicMessage(body));
            }
        }

        private static bool UsesServerTools(JsonObject anthropic) =>
            anthropic["tools"] is JsonArray tools &&
            tools.OfType<JsonObject>().Any(tool => tool["input_schema"] is null);

        private static JsonObject ToChatCompletion(JsonObject anthropic)
        {
            var messages = new JsonArray();
            var system = TextOf(anthropic["system"]);
            if (system.Length > 0) messages.Add(new JsonObject { ["role"] = "system", ["content"] = system });

            foreach (var message in (anthropic["messages"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var role = message["role"]?.GetValue<string>() == "assistant" ? "assistant" : "user";
                if (message["content"] is not JsonArray blocks)
                {
                    messages.Add(new JsonObject { ["role"] = role, ["content"] = TextOf(message["content"]) });
                    continue;
                }

                if (role == "assistant") messages.Add(AssistantMessage(blocks));
                else AddUserMessages(messages, blocks);
            }

            var completion = new JsonObject
            {
                ["model"] = anthropic["model"]?.DeepClone(),
                ["messages"] = messages
            };
            if (anthropic["max_tokens"] is JsonValue maxTokens && maxTokens.TryGetValue<int>(out var max))
                completion["max_tokens"] = max + ThinkingHeadroomTokens;

            if (anthropic["tools"] is JsonArray tools && tools.Count > 0)
            {
                completion["tools"] = new JsonArray(tools.OfType<JsonObject>().Select(tool => (JsonNode)new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool["name"]?.DeepClone(),
                        ["description"] = tool["description"]?.DeepClone(),
                        ["parameters"] = tool["input_schema"]?.DeepClone()
                    }
                }).ToArray());
                var choice = ToolChoice(anthropic["tool_choice"] as JsonObject);
                if (choice is not null) completion["tool_choice"] = choice;
            }

            return completion;
        }

        private static JsonNode? ToolChoice(JsonObject? choice) => choice?["type"]?.GetValue<string>() switch
        {
            "none" => "none",
            "any" => "required",
            "tool" => new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = choice["name"]?.DeepClone() }
            },
            "auto" => "auto",
            _ => null
        };

        private static JsonObject AssistantMessage(JsonArray blocks)
        {
            var text = new StringBuilder();
            var calls = new JsonArray();
            foreach (var block in blocks.OfType<JsonObject>())
            {
                switch (block["type"]?.GetValue<string>())
                {
                    case "text":
                        text.Append(block["text"]?.GetValue<string>());
                        break;
                    case "tool_use":
                        calls.Add(block[ToolCallProperty]?.DeepClone() ?? new JsonObject
                        {
                            ["id"] = block["id"]?.DeepClone(),
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = block["name"]?.DeepClone(),
                                ["arguments"] = block["input"]?.ToJsonString() ?? "{}"
                            }
                        });
                        break;
                }
            }

            var message = new JsonObject { ["role"] = "assistant", ["content"] = text.Length > 0 ? text.ToString() : null };
            if (calls.Count > 0) message["tool_calls"] = calls;
            return message;
        }

        private static void AddUserMessages(JsonArray messages, JsonArray blocks)
        {
            var text = new StringBuilder();
            foreach (var block in blocks.OfType<JsonObject>())
            {
                switch (block["type"]?.GetValue<string>())
                {
                    case "tool_result":
                        messages.Add(new JsonObject
                        {
                            ["role"] = "tool",
                            ["tool_call_id"] = block["tool_use_id"]?.DeepClone(),
                            ["content"] = TextOf(block["content"])
                        });
                        break;
                    case "text":
                        if (text.Length > 0) text.Append("\n\n");
                        text.Append(block["text"]?.GetValue<string>());
                        break;
                }
            }

            if (text.Length > 0) messages.Add(new JsonObject { ["role"] = "user", ["content"] = text.ToString() });
        }

        private static string TextOf(JsonNode? node) => node switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            JsonArray blocks => string.Join("\n\n", blocks.OfType<JsonObject>()
                .Select(block => block["text"]?.GetValue<string>())
                .Where(text => !string.IsNullOrEmpty(text))),
            null => string.Empty,
            _ => node.ToJsonString()
        };

        private static JsonObject ToAnthropicMessage(JsonObject completion)
        {
            var choice = (completion["choices"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault();
            var message = choice?["message"] as JsonObject;
            var content = new JsonArray();
            if (message?["content"] is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0)
                content.Add(new JsonObject { ["type"] = "text", ["text"] = text });

            var calls = (message?["tool_calls"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            foreach (var call in calls)
            {
                content.Add(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = call["id"]?.DeepClone() ?? $"call_{Guid.NewGuid():N}",
                    ["name"] = call["function"]?["name"]?.DeepClone(),
                    ["input"] = Arguments(call["function"]?["arguments"]),
                    [ToolCallProperty] = call.DeepClone()
                });
            }

            var finish = choice?["finish_reason"]?.GetValue<string>();
            var usage = completion["usage"] as JsonObject;
            return new JsonObject
            {
                ["id"] = completion["id"]?.DeepClone(),
                ["type"] = "message",
                ["role"] = "assistant",
                ["model"] = completion["model"]?.DeepClone(),
                ["content"] = content,
                ["stop_reason"] = calls.Count > 0 ? "tool_use" : finish == "length" ? "max_tokens" : "end_turn",
                ["usage"] = new JsonObject
                {
                    ["input_tokens"] = usage?["prompt_tokens"]?.DeepClone() ?? 0,
                    ["output_tokens"] = usage?["completion_tokens"]?.DeepClone() ?? 0
                }
            };
        }

        private static JsonNode Arguments(JsonNode? arguments)
        {
            if (arguments is JsonObject parsed) return parsed.DeepClone();
            try
            {
                return (arguments is JsonValue value && value.TryGetValue<string>(out var json)
                    ? JsonNode.Parse(json) as JsonObject
                    : null) ?? new JsonObject();
            }
            catch (JsonException)
            {
                return new JsonObject();
            }
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode status, JsonObject body) => new(status)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
        };
    }
}
