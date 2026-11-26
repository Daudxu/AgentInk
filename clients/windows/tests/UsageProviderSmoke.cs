using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class UsageProviderSmoke
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static Map Parse(string text) { return (Map)Json.DeserializeObject(text); }
    private static void Check(bool value, string why) { if (!value) throw new Exception(why); }

    private static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "eink-usage-test-" + Guid.NewGuid().ToString("N"));
        string day = Path.Combine(root, "2026", "01", "01");
        Directory.CreateDirectory(day);
        try
        {
            var empty = Parse(UsageProvider.ReadSessions(root, DateTimeOffset.UtcNow));
            Check(empty.ContainsKey("error"), "Expected explicit missing session");
            string session = Path.Combine(day, "rollout-sample.jsonl");
            var lines = new string[] {
                "{\"type\":\"turn_context\",\"payload\":{\"model\":\"model-demo\"}}",
                "{\"type\":\"response_item\",\"payload\":{\"message\":\"do-not-export\"}}",
                "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\","
                    + "\"info\":{\"last_token_usage\":{\"total_tokens\":1000},\"model_context_window\":4000},"
                    + "\"rate_limits\":{\"limit_id\":\"codex\","
                    + "\"primary\":{\"window_minutes\":10080,\"used_percent\":23},"
                    + "\"secondary\":{\"window_minutes\":300,\"used_percent\":99,\"resets_at\":1}}}}",
                "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"rate_limits\":{"
                    + "\"limit_id\":\"extra-model\",\"primary\":{\"window_minutes\":10080,\"used_percent\":91}}}}",
                "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\"," // partial write
            };
            File.WriteAllLines(session, lines);
            string recent = Path.Combine(day, "rollout-recent.jsonl");
            File.WriteAllText(recent, "{\"type\":\"turn_context\",\"payload\":{\"model\":\"unrelated\"}}");
            File.SetLastWriteTimeUtc(recent, DateTime.UtcNow.AddSeconds(3));
            string result = UsageProvider.ReadSessions(root, DateTimeOffset.UtcNow);
            var codex = (Map)Parse(result)["codex"];
            Check(!result.Contains("do-not-export"), "Unexpected chat text");
            Check((string)codex["model"] == "model-demo", "Missing model");
            Check(Convert.ToInt32(codex["context_used"]) == 25, "Invalid context estimate");
            Check(Convert.ToInt32(codex["weekly_used"]) == 23, "Invalid weekly window");
            Check(Convert.ToInt32(codex["five_hour_used"]) == 0, "Expired window should reset to 0");
            string file = Path.Combine(root, "usage.json");
            File.WriteAllText(file, "{\"cursor\":{\"usage\":35}}");
            Environment.SetEnvironmentVariable("EINK_CURSOR_USAGE_FILE", file);
            string selection = Path.Combine(root, "cursor-selection.txt");
            var snapshot = Parse(UsageProvider.ReadCursorJson(selection));
            string saved = UsageProvider.SetCursorFile(file, selection);
            Check(Parse(saved).ContainsKey("cursor"), saved);
            UsageProvider.SetCursorFile(file, selection);
            File.WriteAllText(file, "{\"cursor\":{\"usage\":42}}");
            Environment.SetEnvironmentVariable("EINK_CURSOR_USAGE_FILE", null);
            var updated = Parse(UsageProvider.ReadCursorJson(selection));
            Check(Convert.ToInt32(((Map)updated["cursor"])["usage"]) == 42, "Saved file updates ignored");
            File.WriteAllText(file, "{\"cursor\":{\"usage\":35}}");
            File.Delete(selection);
            Check((string)snapshot["source"] == "cursor" && snapshot["updated_at"] != null, "Missing Cursor source metadata");
            Check(Convert.ToInt32(((Map)snapshot["cursor"])["usage"]) == 35, "Incorrect Cursor usage");
            var imported = Parse(UsageProvider.ReadFileJson(file));
            Check(!imported.ContainsKey("codex") && Convert.ToInt32(((Map)imported["cursor"])["usage"]) == 35,
                "Partial import incorrectly modifies other source");
            File.WriteAllText(file, "{\"cursor\":{\"usage\":103}}");
            Check(Parse(UsageProvider.ReadFileJson(file)).ContainsKey("error"), "Out-of-range import accepted");
            string agFile = Path.Combine(root, "ag-usage.json");
            string agSelection = Path.Combine(root, "ag-selection.txt");
            File.WriteAllText(agFile, "{\"antigravity\":{\"gemini_5h\":96,\"gemini_weekly\":98,\"gemini_5h_reset\":\"4h 44m\",\"claude_5h\":100,\"claude_weekly\":100}}");
            var agSaved = Parse(UsageProvider.SetAntigravityFile(agFile, agSelection));
            Check(agSaved.ContainsKey("antigravity") && Convert.ToInt32(((Map)agSaved["antigravity"])["gemini_5h"]) == 96, "Antigravity file save failed");
            File.WriteAllText(agFile, "{\"models\":[{\"model_id\":\"gemini-3.7-pro\",\"quota\":{\"remaining_fraction\":0.82,\"reset_delay\":\"3h 10m\"}},{\"model_id\":\"claude-sonnet-4-5\",\"quota\":{\"remaining_fraction\":0.91,\"reset_delay\":\"2h 00m\"}}]}");
            var agModels = Parse(UsageProvider.ReadAntigravityJson(agSelection));
            Check(Convert.ToInt32(((Map)agModels["antigravity"])["gemini_5h"]) == 82, "agusage gemini parse failed");
            Check(Convert.ToInt32(((Map)agModels["antigravity"])["claude_5h"]) == 91, "agusage claude parse failed");
            File.WriteAllText(agFile, "{\"models\":[{\"model_id\":\"gemini-pro\",\"quota\":{\"remaining_fraction\":0.82}},{\"model_id\":\"gemini-flash\",\"quota\":{\"remaining_fraction\":0.35,\"reset_delay\":\"2h 00m\"}}]}");
            var grouped = (Map)Parse(UsageProvider.ReadAntigravityJson(agSelection))["antigravity"];
            Check(grouped["gemini_weekly"] == null, "Second agusage model invented weekly quota");
            Check(Convert.ToInt32(grouped["gemini_5h"]) == 35 && (string)grouped["gemini_5h_reset"] == "2h 00m", "agusage family minimum incorrect");
            File.Delete(agSelection);
            File.Delete(agFile);
            Console.WriteLine("Usage provider smoke tests passed.");
        }
        catch(Exception e) { Console.WriteLine(e.Message); return 1; }
        finally
        {
            File.Delete(Path.Combine(root, "cursor-selection.txt"));
            foreach (var path in Directory.GetFiles(day)) File.Delete(path);
            File.Delete(Path.Combine(root, "usage.json"));
            Directory.Delete(day);
            Directory.Delete(Path.GetDirectoryName(day));
            Directory.Delete(Path.Combine(root, "2026"));
            Directory.Delete(root);
        }
        return 0;
    }
}
