using System.Text.Json;
using Kards.Ui.OrcBridge.OrcText;
using Orc.Game.Cards;

namespace Kards.Ui.OrcBridge;

/// <summary>
/// 把"中文效果文本 → 前端结构化图（DesktopJson）"转成引擎原生 <see cref="KeywordProgram"/>。
/// <para>
/// 为什么需要：旧文本词条走 EffectSnapshot → 宿主门面 csx，外部服务端没有宿主的
/// <c>DesktopNativeRuntime.Bind</c>，效果不跑。而 program 词条由引擎原生执行，
/// 联机/内嵌都能触发（2026-12-10 已验证）。本转换器把可安全映射的文本词条转过去，
/// 共用同一条注册链。不可映射时返回 null，调用方退回旧 snapshots 路径——不猜、不降级成半截效果。
/// <para>
/// 数据源是 <c>OrcCompiledEffect.Effect.DesktopJson</c> 里的 <c>actions[]</c>：
/// <c>OrcParsedEffect.Ops</c> 在 lower 后只剩一个 csx 逃生舱，原始语义在图里。
/// </para>
/// </summary>
internal static class TextKeywordProgram
{
    public static KeywordProgram? TryCompile(string keywordId, string text, string cardType = "unit")
    {
        var compiled = OrcInspector.CompileText(keywordId, text, cardType);
        if (!compiled.ParseComplete || compiled.Effects.Count == 0) return null;

        var handlers = new List<KeywordEventHandler>();
        foreach (var raw in compiled.Effects)
        {
            if (string.IsNullOrWhiteSpace(raw.Effect.DesktopJson)) return null;
            using var doc = JsonDocument.Parse(raw.Effect.DesktopJson!);
            var root = doc.RootElement;
            var trigger = root.TryGetProperty("trigger", out var t) ? t.GetString() : null;
            var events = HookFromTrigger(trigger);
            if (events.Length == 0) return null;

            if (!root.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array)
                return null;
            if (!TryActions(actions, out var programActions)) return null;

            // 可映射的图当前都是"对自己生效"（let query self + changeAttribute refAll），
            // 与已验证的 program 用例口径一致：subject=self。
            const string subject = "self";
            foreach (var ev in events)
                handlers.Add(new KeywordEventHandler { Event = ev, Subject = subject, Actions = [.. programActions] });
        }
        return handlers.Count == 0 ? null : new KeywordProgram { Handlers = [.. handlers] };
    }

    private static string[] HookFromTrigger(string? trigger) => trigger switch
    {
        "deploy" => ["unit.deployed"],
        "play" or "order" => ["card.played"],
        "counter" => ["card.countered"],
        "attack" => ["unit.attacks"],
        "death" => ["card.died"],
        "turnStart" => ["turn.start"],
        "turnEnd" => ["turn.end"],
        _ => []
    };

    private static bool TryActions(JsonElement actions, out List<KeywordProgramAction> result)
    {
        result = [];
        string? selfBinding = null;
        int attack = 0, defense = 0;
        bool sawAttribute = false;

        foreach (var node in actions.EnumerateArray())
        {
            var op = node.TryGetProperty("op", out var o) ? o.GetString() : null;
            switch (op)
            {
                case "let" when node.TryGetProperty("name", out var n):
                    if (node.TryGetProperty("value", out var v)
                        && v.TryGetProperty("query", out var q)
                        && q.TryGetProperty("sel", out var sel) && sel.GetString() == "self")
                        selfBinding = n.GetString();
                    break;
                case "changeAttribute":
                    var property = Text(node, "property");
                    var mode = Text(node, "mode");
                    var value = Int(node, "value");
                    if (mode != "add" && mode != "sub") return false;
                    if (mode == "sub") value = -value;
                    if (property == "attack") { attack += value; sawAttribute = true; }
                    else if (property == "defense") { defense += value; sawAttribute = true; }
                    else return false;
                    break;
                case "draw":
                    result.Add(new KeywordProgramAction { Op = "draw", Target = "self", Value = Int(node, "count", 1).ToString() });
                    break;
                case "damage":
                    result.Add(new KeywordProgramAction { Op = "damage", Target = "eventUnit", Value = Int(node, "amount").ToString() });
                    break;
                case "grant" or "keyword.grant" or "keyword.remove":
                    // 词条授权要先经过 BindKeyword 映射中文名→引擎 id，而这里没有 vocabulary 上下文；
                    // 宁可退回旧路径，也不写错 id 造成"卡面在、效果不跑"。
                    return false;
                default:
                    return false; // 未知 op：整条退回旧路径，不做半截转换
            }
        }

        if (sawAttribute)
            result.Insert(0, new KeywordProgramAction
            {
                Op = "buff", Target = selfBinding is null ? "self" : "self",
                Value = attack.ToString(), Second = defense.ToString(),
            });
        return result.Count > 0;
    }

    private static string Text(JsonElement o, string key)
        => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static int Int(JsonElement o, string key, int fallback = 0)
        => o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : fallback;
}
