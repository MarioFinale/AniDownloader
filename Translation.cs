using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Collections.Generic;
namespace AniDownloaderTerminal
{
    public class Translation
    {
        private readonly string _translateEndpoint;
        private readonly string _refineEndpoint;
        private readonly HttpClient _httpClient;
        public record TranslationResult(bool Successful, string Response, string TranslationText);
        public record RefinementResult(bool Successful, string Response, string RefinedText);
        public Translation(string apiEndPoint, string refineEndpoint)
        {
            _translateEndpoint = apiEndPoint ?? throw new ArgumentNullException(nameof(apiEndPoint));
            _refineEndpoint = refineEndpoint ?? throw new ArgumentNullException(nameof(refineEndpoint));
            _httpClient = new HttpClient();
        }
        public async Task<TranslationResult> TranslateTextAsync(string sourceLang, string destLang, string[] batch)
        {
            if (batch == null || batch.Length == 0) return new TranslationResult(false, "Empty batch", "");

            // Define punctuation endings (expand as needed)
            var punctuation = new HashSet<char> { '.', '?', '!', ';', '…' };
            var ellipsis = "..."; // Handle ellipsis separately if needed

            // Group consecutive batch elements where previous doesn't end with punctuation
            var groups = new List<List<string>>();
            var currentGroup = new List<string> { batch[0] };
            for (int i = 1; i < batch.Length; i++)
            {
                string prev = currentGroup.Last().TrimEnd();
                bool endsWithPunct = !string.IsNullOrEmpty(prev) &&
                                     (punctuation.Contains(prev.Last()) || prev.EndsWith(ellipsis));

                if (endsWithPunct)
                {
                    // Start new group
                    groups.Add(currentGroup);
                    currentGroup = new List<string> { batch[i] };
                }
                else
                {
                    // Merge into current group
                    currentGroup.Add(batch[i]);
                }
            }
            groups.Add(currentGroup); // Add the last group

            // Prepare to collect all translated batch elements
            var translatedBatches = new List<string>();
            var responses = new List<string>();

            foreach (var group in groups)
            {
                // Track original line counts for each batch element in the group
                var originalLineCounts = new List<int>();
                var mergedText = new StringBuilder();
                foreach (string text in group)
                {
                    var lines = text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                    originalLineCounts.Add(lines.Length);
                    if (mergedText.Length > 0) mergedText.Append('\n');
                    mergedText.Append(text);
                }

                // Translate the merged group
                TranslationResult groupResult = await TranslateTextAsync(sourceLang, destLang, mergedText.ToString());
                if (!groupResult.Successful)
                {
                    // Handle failure (e.g., skip or propagate)
                    continue;
                }

                responses.Add(groupResult.Response);

                // Split translated text back into lines
                var translatedLines = groupResult.TranslationText.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);

                // Reconstruct original batch elements by partitioning lines
                int lineIndex = 0;
                for (int j = 0; j < group.Count; j++)
                {
                    int count = originalLineCounts[j];
                    var segmentLines = translatedLines.Skip(lineIndex).Take(count);
                    translatedBatches.Add(string.Join("\n", segmentLines));
                    lineIndex += count;
                }
            }

            // Combine all translated batches and responses
            string combinedTranslation = string.Join("\n", translatedBatches); // Or use a different separator if needed
            string combinedResponses = string.Join("\n", responses);
            return new TranslationResult(true, combinedResponses, combinedTranslation);
        }

        public async Task<TranslationResult> TranslateTextAsync(string sourceLang, string destLang, string text)
        {
            if (string.IsNullOrWhiteSpace(sourceLang)) throw new ArgumentException("Source language is required", nameof(sourceLang));
            if (string.IsNullOrWhiteSpace(destLang)) throw new ArgumentException("Destination language is required", nameof(destLang));
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Text to translate is required", nameof(text));
            var sentences = text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var payload = new
            {
                text = sentences,
                src_lang = sourceLang,
                tgt_lang = destLang,
                batch_size = 1 // Adjust for your needs; lower for more frequent updates
            };
            var jsonPayload = JsonSerializer.Serialize(payload);
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            var request = new HttpRequestMessage(HttpMethod.Post, _translateEndpoint)
            {
                Content = content
            };
            try
            {
                // Use SendAsync with ResponseHeadersRead to get the response after headers, without buffering the content
                var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                {
                    var errorContent = await response.Content.ReadAsStringAsync();
                    return new TranslationResult(false, errorContent, $"HTTP error: {response.StatusCode}");
                }
                // Read streamed response line-by-line
                var translatedTexts = new List<string>();
                var fullResponse = new StringBuilder();
                using var stream = await response.Content.ReadAsStreamAsync();
                using var reader = new StreamReader(stream);
                string? line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    fullResponse.AppendLine(line);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        var jsonChunk = JsonSerializer.Deserialize<Dictionary<string, object>>(line);
                        if (jsonChunk != null)
                        {
                            if (jsonChunk.ContainsKey("heartbeat"))
                            {
                                // Ignore heartbeat
                                continue;
                            }
                            else if (jsonChunk.TryGetValue("translated_text", out var translated))
                            {
                                translatedTexts.Add(translated.ToString()!);
                                Console.WriteLine(translated.ToString());
                            }
                            else if (jsonChunk.TryGetValue("error", out var error))
                            {
                                return new TranslationResult(false, fullResponse.ToString(), $"Stream error: {error}");
                            }
                        }
                    }
                }
                // Combine translations (e.g., for batches)
                var combinedTranslation = string.Join("\n", translatedTexts); // Or JsonSerializer.Serialize(translatedTexts) if you want a JSON array
                return new TranslationResult(true, fullResponse.ToString(), combinedTranslation);
            }
            catch (Exception ex)
            {
                return new TranslationResult(false, ex.Message, "Exception occurred during translation request.");
            }
        }
        public async Task<RefinementResult> RefineTextAsync(string sourceLang, string destLang, string[] batch)
        {
            List<string> translations = [];
            List<string> responses = [];
            foreach (string text in batch)
            {
                RefinementResult result = await RefineTextAsync(sourceLang, destLang, text);
                if (result == null) continue;
                if (!result.Successful) continue;
                translations.Add(result.RefinedText);
                responses.Add(result.Response);
            }
            string combinedTranslation = string.Join("\n", translations);
            string combinedResponses = string.Join("\n", responses);
            return new RefinementResult(true, combinedResponses.ToString(), combinedTranslation);
        }
        public async Task<RefinementResult> RefineTextAsync(string sourceLang, string destLang, string text)
        {
            if (string.IsNullOrWhiteSpace(sourceLang)) throw new ArgumentException("Source language is required", nameof(sourceLang));
            if (string.IsNullOrWhiteSpace(destLang)) throw new ArgumentException("Destination language is required", nameof(destLang));
            if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Text to refine is required", nameof(text));
            var sentences = text.Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            var payload = new
            {
                text = sentences,
                src_lang = sourceLang,
                tgt_lang = destLang,
                batch_size = 1 // Adjust for your needs; lower for more frequent updates
            };
            var jsonPayload = JsonSerializer.Serialize(payload);
            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
            var request = new HttpRequestMessage(HttpMethod.Post, _refineEndpoint)
            {
                Content = content
            };
            try
            {
                // Use SendAsync with ResponseHeadersRead to get the response after headers, without buffering the content
                var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                if (!response.IsSuccessStatusCode)
                {
                    var errorContent = await response.Content.ReadAsStringAsync();
                    return new RefinementResult(false, errorContent, $"HTTP error: {response.StatusCode}");
                }
                // Read streamed response line-by-line
                var translatedTexts = new List<string>();
                var fullResponse = new StringBuilder();
                using var stream = await response.Content.ReadAsStreamAsync();
                using var reader = new StreamReader(stream);
                string? line;
                while ((line = await reader.ReadLineAsync()) != null)
                {
                    fullResponse.AppendLine(line);
                    if (!string.IsNullOrWhiteSpace(line))
                    {
                        var jsonChunk = JsonSerializer.Deserialize<Dictionary<string, object>>(line);
                        if (jsonChunk != null)
                        {
                            if (jsonChunk.ContainsKey("heartbeat"))
                            {
                                // Ignore heartbeat
                                continue;
                            }
                            else if (jsonChunk.TryGetValue("translated_text", out var translated))
                            {
                                translatedTexts.Add(translated.ToString()!);
                                Console.WriteLine(translated.ToString());
                            }
                            else if (jsonChunk.TryGetValue("error", out var error))
                            {
                                return new RefinementResult(false, fullResponse.ToString(), $"Stream error: {error}");
                            }
                        }
                    }
                }
                // Combine translations (e.g., for batches)
                var combinedTranslation = string.Join("\n", translatedTexts); // Or JsonSerializer.Serialize(translatedTexts) if you want a JSON array
                return new RefinementResult(true, fullResponse.ToString(), combinedTranslation);
            }
            catch (Exception ex)
            {
                return new RefinementResult(false, ex.Message, "Exception occurred during translation request.");
            }
        }
    }
}