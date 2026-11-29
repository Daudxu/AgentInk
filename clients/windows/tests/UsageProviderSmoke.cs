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

            // Regression 1: long JSONL line (>512 chars before "type") + cross-session rate_limits & timestamp selection
            string codexMultiRoot = Path.Combine(root, "codex-multi", "2026", "11", "28");
            Directory.CreateDirectory(codexMultiRoot);
            string olderRatesFile = Path.Combine(codexMultiRoot, "rollout-older-rates.jsonl");
            string newerRatesFile = Path.Combine(codexMultiRoot, "rollout-newer-rates.jsonl");
            string activeNoRatesFile = Path.Combine(codexMultiRoot, "rollout-active-norates.jsonl");
            string pad = new string('x', 700);
            File.WriteAllLines(olderRatesFile, new[] {
                "{\"timestamp\":\"2026-11-28T08:00:00Z\",\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-old\"}}",
                "{\"timestamp\":\"2026-11-28T08:05:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"total_tokens\":500},\"model_context_window\":1000},\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"window_minutes\":300,\"used_percent\":12},\"secondary\":{\"window_minutes\":10080,\"used_percent\":40}}}}"
            });
            File.WriteAllLines(newerRatesFile, new[] {
                "{\"timestamp\":\"2026-11-28T10:00:00Z\",\"padding\":\"" + pad + "\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"total_tokens\":200},\"model_context_window\":1000},\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"window_minutes\":300,\"used_percent\":55},\"secondary\":{\"window_minutes\":10080,\"used_percent\":88}}}}"
            });
            File.WriteAllLines(activeNoRatesFile, new[] {
                "{\"timestamp\":\"2026-11-28T10:05:00Z\",\"padding\":\"" + pad + "\",\"type\":\"turn_context\",\"payload\":{\"model\":\"gpt-active\",\"effort\":\"high\"}}",
                "{\"timestamp\":\"2026-11-28T10:06:00Z\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"last_token_usage\":{\"total_tokens\":300},\"model_context_window\":1000}}}"
            });
            // Even if olderRatesFile has a fresher file mtime than newerRatesFile, event timestamp (10:00 vs 08:05) must win.
            File.SetLastWriteTimeUtc(newerRatesFile, DateTime.UtcNow.AddMinutes(-10));
            File.SetLastWriteTimeUtc(olderRatesFile, DateTime.UtcNow.AddMinutes(-2));
            File.SetLastWriteTimeUtc(activeNoRatesFile, DateTime.UtcNow);
            var multiCodex = (Map)Parse(UsageProvider.ReadSessions(Path.Combine(root, "codex-multi"), DateTimeOffset.UtcNow))["codex"];
            Check((string)multiCodex["model"] == "gpt-active · high", "Active session model lost or truncated past 512 bytes");
            Check(Convert.ToDouble(multiCodex["context_used"]) == 30.0, "Active session context_used mismatch");
            Check(Convert.ToDouble(multiCodex["five_hour_used"]) == 55.0, "Newest timestamp 5H rate_limit should win across sessions");
            Check(Convert.ToDouble(multiCodex["weekly_used"]) == 88.0, "Newest timestamp Weekly rate_limit should win across sessions");
            foreach (var p in Directory.GetFiles(codexMultiRoot)) File.Delete(p);
            Directory.Delete(codexMultiRoot);
            Directory.Delete(Path.Combine(root, "codex-multi", "2026", "11"));
            Directory.Delete(Path.Combine(root, "codex-multi", "2026"));
            Directory.Delete(Path.Combine(root, "codex-multi"));

            // Regression 2: CodexCli ParseJson & MergeCodex
            DateTimeOffset fixedNow = DateTimeOffset.Parse("2026-11-29T00:00:00Z");
            long futureReset = fixedNow.ToUnixTimeSeconds() + 3600;
            string rpcRaw = "{\"id\":2,\"result\":{\"rateLimitsByLimitId\":{\"codex\":{\"limitId\":\"codex\",\"primary\":{\"usedPercent\":0,\"windowDurationMins\":300,\"resetsAt\":" + futureReset + "},\"secondary\":{\"usedPercent\":100,\"windowDurationMins\":10080,\"resetsAt\":" + futureReset + "}}}}}";
            var cliParsed = Parse(CodexCli.ParseJson(rpcRaw, fixedNow));
            var cliCodex = (Map)cliParsed["codex"];
            Check(Convert.ToDouble(cliCodex["five_hour_used"]) == 0.0, "CodexCli 5H parse failed");
            Check(Convert.ToDouble(cliCodex["weekly_used"]) == 100.0, "CodexCli weekly parse failed");

            string staleSession = "{\"type\":\"usage\",\"source\":\"codex\",\"updated_at\":\"2026-11-28T00:00:00Z\",\"codex\":{\"model\":\"gpt-6\",\"context_used\":42,\"five_hour_used\":10,\"weekly_used\":20}}";
            var merged = (Map)Parse(UsageProvider.MergeCodex(CodexCli.ParseJson(rpcRaw, fixedNow), staleSession))["codex"];
            Check((string)merged["model"] == "gpt-6" && Convert.ToDouble(merged["context_used"]) == 42.0, "MergeCodex should preserve session model/context");
            Check(Convert.ToDouble(merged["five_hour_used"]) == 0.0 && Convert.ToDouble(merged["weekly_used"]) == 100.0, "MergeCodex should override with live rate limits");

            var cliOnly = (Map)Parse(UsageProvider.MergeCodex(CodexCli.ParseJson(rpcRaw, fixedNow), "{\"type\":\"usage\",\"source\":\"codex\",\"error\":\"no sessions\"}"))["codex"];
            Check(Convert.ToDouble(cliOnly["weekly_used"]) == 100.0, "MergeCodex should succeed even with no local sessions");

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
