using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace AniDownloaderTerminal
{
    // Extension or separate class for ASS handling
    public class AssSubtitleHandler
    {
        private const string BatchSplitter = "|||TRANSLATION_SPLIT|||";  // Unique delimiter unlikely to appear in translations

        // Method 1: Parse ASS file and return original lines + list of (line index, extracted text) tuples
        public (string[] OriginalLines, List<(int Index, string Text)> Dialogues) ParseAssFile(string filePath)
        {
            if (!File.Exists(filePath))
            {
                throw new FileNotFoundException($"ASS file not found: {filePath}");
            }

            var originalLines = File.ReadAllLines(filePath);
            var dialogues = new List<(int Index, string Text)>();

            for (int i = 0; i < originalLines.Length; i++)
            {
                var line = originalLines[i];
                if (line.StartsWith("Dialogue:"))
                {
                    var parts = line.Split(new[] { ',' }, 10);
                    if (parts.Length == 10)
                    {
                        var text = parts[9].Trim();
                        // Strip ASS override tags {} for cleaner translation
                        text = Regex.Replace(text, @"{[^}]*}", "");
                        // Replace \N with \n for natural multi-line handling
                        text = text.Replace("\\N", "\n");
                        dialogues.Add((i, text));
                    }
                }
            }

            return (originalLines, dialogues);
        }

        // Method 2: Translate the extracted dialogues (texts only) using the API
        public async Task<List<string>> TranslateDialoguesAsync(List<string> texts, Translation translation, string sourceLang, string destLang, int apiBatchSize = 50)
        {
            List<string> translatedTexts = [];

            for (int i = 0; i < texts.Count; i += apiBatchSize)
            {
                List<string> batch = texts.Skip(i).Take(apiBatchSize).ToList();
                var result = await translation.TranslateTextAsync(sourceLang, destLang, [.. batch]); 
                if (result.Successful)
                {
                    // Split using the unique delimiter (update your client to join with this instead of \n)
                    var translatedBatch = result.TranslationText.Split(new[] { BatchSplitter }, StringSplitOptions.None);
                    translatedTexts.AddRange(translatedBatch.Select(t => t.Replace("\n", "\\N")));  // Replace back to \N for ASS format
                }
                else
                {
                    throw new Exception($"Translation failed: {result.Response}");
                }
            }

            return translatedTexts;
        }

        // Method 3: Refine the extracted dialogues (texts only) using the API
        public async Task<List<string>> RefineDialoguesAsync(List<string> texts, Translation translation, string sourceLang, string destLang, int apiBatchSize = 50)
        {
            List<string> refinedTexts = [];

            for (int i = 0; i < texts.Count; i += apiBatchSize)
            {
                List<string> batch = texts.Skip(i).Take(apiBatchSize).ToList();
                Translation.RefinementResult result = await translation.RefineTextAsync(sourceLang, destLang, [.. batch]);  
                if (result.Successful)
                {
                    // Split using the unique delimiter (update your client to join with this instead of \n)
                    string[] translatedBatch = result.RefinedText.Split(new[] { BatchSplitter }, StringSplitOptions.None);
                    refinedTexts.AddRange(translatedBatch.Select(t => t.Replace("\n", "\\N")));  // Replace back to \N for ASS format
                }
                else
                {
                    throw new Exception($"Refinement failed: {result.Response}");
                }
            }

            return refinedTexts;
        }

        // Optional: Reconstruct method to combine everything
        public void ReconstructAssFile(string outputPath, string[] originalLines, List<(int Index, string Text)> dialogues, List<string> translatedTexts)
        {
            if (dialogues.Count != translatedTexts.Count)
            {
                throw new ArgumentException("Number of dialogues and translations must match.");
            }

            var newLines = originalLines.ToArray();  // Copy to modify

            for (int j = 0; j < dialogues.Count; j++)
            {
                var (index, _) = dialogues[j];
                var parts = newLines[index].Split(new[] { ',' }, 10);
                parts[9] = translatedTexts[j];  // Insert translated text (tags were stripped; if preserved, adjust accordingly)
                newLines[index] = string.Join(",", parts);
            }

            File.WriteAllLines(outputPath, newLines);
        }
    }
}