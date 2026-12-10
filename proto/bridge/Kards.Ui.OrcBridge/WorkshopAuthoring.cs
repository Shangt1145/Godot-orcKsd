using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Kards.Ui.Contracts;
using Kards.Ui.Core;
using Orc.Cards;
using Orc.Game.Cards;

namespace Kards.Ui.OrcBridge;

public static class WorkshopAuthoring
{
    internal static IReadOnlyList<DiyNationDraft> NetworkNations(string packId)
    {
        var parent = _packs.FirstOrDefault(p => p.Id == packId)?.BasePackId;
        return _packs.Where(p => p.Id == packId || p.Id == parent).SelectMany(p => p.Nations).ToArray();
    }
    /// <summary>
    /// 本包词条的**显示名**（引擎 id → 玩家写的名字），随 <c>workshop.presentation.json</c> 走。
    ///
    /// <para>
    /// 规则在 <c>network-vocabulary.json</c> 里，但那里只有引擎 id（<c>kw-…&lt;hash&gt;</c>）。
    /// 不带名字的话，收包人的卡面会显示成一串 <c>◇ kw-76e1c7658f9a…</c>——规则对、名字没有，
    /// 等于"词条不齐"。所以名字单独进展示层，和 <c>nations</c> 一个路子。
    /// </para>
    /// </summary>
    internal static System.Text.Json.Nodes.JsonArray NetworkKeywordNames(IEnumerable<string> packIds)
    {
        var selected = packIds.ToHashSet(StringComparer.Ordinal);
        var result = new System.Text.Json.Nodes.JsonArray();
        foreach (var keyword in _packs.Where(p => selected.Contains(p.Id)).SelectMany(p => p.Keywords))
            if (_keywords.TryGetValue(keyword.Id, out var engine))
                result.Add(new System.Text.Json.Nodes.JsonObject { ["id"] = engine, ["name"] = keyword.Name });
        return result;
    }
    internal static System.Text.Json.Nodes.JsonArray NetworkVocabulary(IEnumerable<string> packIds)
    {
        var selected = packIds.ToHashSet(StringComparer.Ordinal);
        var result = new System.Text.Json.Nodes.JsonArray();
        foreach (var k in _packs.Where(p => selected.Contains(p.Id)).SelectMany(p => p.Keywords))
        {
            if (!_keywords.TryGetValue(k.Id, out var id)) throw new InvalidDataException("词条无法编译：" + k.Name);
            var row = new System.Text.Json.Nodes.JsonObject { ["id"] = id, ["battle"] = k.Battle };
            if (k.ProgramJson is { } json)
            {
                var program = KeywordProgram.Parse(json);
                string BindKeyword(string key) => key.Length == 0 ? "" : _keywords.TryGetValue(key, out var authored) ? authored : KeywordRegistry.IsDefined(key) ? key : DiyCardCompiler.EngineKeywordId(key);
                KeywordProgramAction[] Bind(KeywordProgramAction[] actions) => actions.Select(a => a with { Key = a.Op is "keyword.grant" or "keyword.remove" ? BindKeyword(a.Key) : a.Key, Then = Bind(a.Then), Else = Bind(a.Else) }).ToArray();
                program = program with { Handlers = program.Handlers.Select(h => h with { Actions = Bind(h.Actions) }).ToArray(), Skills = program.Skills.Select(s => s with { Actions = Bind(s.Actions) }).ToArray() };
                row["program"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(program));
            }
            else if (TextProgramFor(k) is { } textProgram)
            {
                // 文本词条可安全转 program 时写 program——外部服务端已支持原生注册与触发。
                // 与 Configure 共用同一份缓存，保证两端语义一致。
                row["program"] = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(textProgram));
            }
            else row["snapshots"] = new System.Text.Json.Nodes.JsonArray(CompileKeyword(k).Select(s => System.Text.Json.Nodes.JsonNode.Parse(PrefabJson.SerializeForDisk(s))).ToArray());
            result.Add(row);
        }
        return result;
    }
    private static IReadOnlyList<DiyPackDraft> _packs=[];
    // 文本 → program 的转换结果缓存：Configure 与 NetworkVocabulary 必须写同一份，
    // 否则"宿主注册成 program、联机包却写 snapshots"会造成两端行为不一致。
    private static readonly Dictionary<(string Id, string Text), KeywordProgram?> TextPrograms = new();
    private static KeywordProgram? TextProgramFor(DiyKeywordDraft k)
    {
        var key = (k.Id, k.EffectText);
        if (TextPrograms.TryGetValue(key, out var cached)) return cached;
        var program = TextKeywordProgram.TryCompile(k.Id, k.EffectText);
        TextPrograms[key] = program;
        return program;
    }
    private static IReadOnlyDictionary<string,string> _keywords=new Dictionary<string,string>();
    public static IReadOnlyDictionary<string,string> Errors {get;private set;}=new Dictionary<string,string>();
    public static IReadOnlyList<DiyNationDraft> Nations=>_packs.SelectMany(p=>p.Nations).ToArray();
    public static IReadOnlyList<UiDiyChoice> KeywordChoices=>_packs.SelectMany(p=>p.Keywords).Select(k=>new UiDiyChoice(k.Id,k.Name)).ToArray();
    public static IReadOnlyDictionary<string,string> PackNames=>_packs.ToDictionary(p=>p.Id,p=>p.Name);
    /// <summary>工坊包清单（收藏页磁贴/来源筛选消费；Id 保留 pack/ 前缀，CardCount 按当前 DIY 卡归属统计）。</summary>
    public static IReadOnlyList<PackDescriptor> AuthoredPacks {get;private set;}=[];
    public static IReadOnlySet<string> EditedCardIds {get;private set;}=new HashSet<string>();
    public static bool TryKeyword(string id,out string engine)=>_keywords.TryGetValue(id,out engine!);
    /// <summary>词条显示名：先查自己的草稿库，再查已装卡包（导出包靠后者还原名字），都没有＝原样返回引擎 id。</summary>
    public static string KeywordLabel(string id)=>_packs.SelectMany(p=>p.Keywords).FirstOrDefault(k=>k.Id==id||_keywords.GetValueOrDefault(k.Id)==id)?.Name
        ??OrcEngineHost.NativeKeywords.FirstOrDefault(k=>k.Id==id)?.Label??id;
    public static string NationLabel(string id)=>Nations.FirstOrDefault(n=>n.Id==id)?.Name??OrcEngineHost.NativeNations.FirstOrDefault(n=>n.Id==id)?.Label??id;
    public static DiyKeywordDraft? Keyword(string id)=>_packs.SelectMany(p=>p.Keywords).FirstOrDefault(k=>k.Id==id);
    public static int ParameterDefault(string id)
    {try{return Keyword(id)?.ProgramJson is { } json?KeywordProgram.Parse(json).DefaultValue:1;}catch(InvalidDataException){return 1;}}
    public static string? ValidateKeyword(DiyKeywordDraft keyword)
    {
        try{if(keyword.ProgramJson is { } program)KeywordProgram.Parse(program);else CompileKeyword(keyword);return null;}catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or JsonException){return e.Message;}
    }
    private static EffectSnapshot[] CompileKeyword(DiyKeywordDraft keyword)
    {
        var effects=keyword.Effects;
        if(effects.Length==0)
        {
            var parsed=OrcInspector.CompileText(keyword.Id,keyword.EffectText,"unit");
            if(!parsed.ParseComplete||!parsed.AllCompiled)throw new InvalidDataException(string.Join("；",parsed.Problems));
            effects=parsed.Parse.Effects.Select(OrcEffectEditing.ToDraft).ToArray();
        }
        var compiled=OrcEffectEditing.Compile(keyword.Id,effects);
        if(compiled.Any(e=>e.Error is not null))throw new InvalidDataException(string.Join("；",compiled.Where(e=>e.Error is not null).Select(e=>e.Error)));
        var snapshots=compiled.SelectMany(e=>e.Snapshots).ToArray();if(snapshots.Length==0)throw new InvalidDataException("请为词条填写可执行的效果");return snapshots;
    }
    public static void Configure(DiyWorkshopLibrary library,IReadOnlyList<DiyCardDraft> cards)
    {
        var packs=library.Packs;var keywords=new Dictionary<string,string>();var errors=new Dictionary<string,string>();
        var ids=packs.SelectMany(p=>p.Keywords).ToDictionary(k=>k.Id,k=>k.Id+"."+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(k))))[..16].ToLowerInvariant());
        foreach(var n in packs.SelectMany(p=>p.Nations))Faction.RegisterCustom(n.Id);
        foreach(var k in packs.SelectMany(p=>p.Keywords))
        {
            try{
            var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(k))))[..16].ToLowerInvariant();
            var engineId=k.Id+"."+hash;
            if(k.ProgramJson is { } program)
            {
                var definition=KeywordProgram.Parse(program);
                string BindKeyword(string key)=>key.Length==0?"":ids.TryGetValue(key,out var authored)?authored:KeywordRegistry.IsDefined(key)?key:DiyCardCompiler.EngineKeywordId(key);
                KeywordProgramAction[] Bind(KeywordProgramAction[] actions)=>actions.Select(a=>a with{Key=a.Op is "keyword.grant" or "keyword.remove"?BindKeyword(a.Key):a.Key,Then=Bind(a.Then),Else=Bind(a.Else)}).ToArray();
                definition=definition with{Handlers=definition.Handlers.Select(h=>h with{Actions=Bind(h.Actions)}).ToArray(),Skills=definition.Skills.Select(s=>s with{Actions=Bind(s.Actions)}).ToArray()};
                ProgramKeywordComponent.Register(engineId,definition,k.Battle);
            }
            else if (TextProgramFor(k) is { } textProgram)
            {
                // 文本词条优先走引擎原生 program：外部服务端无需宿主程序集即可触发。
                // 只在全部 op 可安全映射时才走这条，否则退回 snapshots 旧路径。
                ProgramKeywordComponent.Register(engineId, textProgram, k.Battle);
            }
            else DeclarativeKeywordComponent.Register(engineId,CompileKeyword(k),k.Battle);
            keywords[k.Id]=engineId;
            }catch(Exception e)when(e is InvalidDataException or InvalidOperationException or ArgumentException or JsonException){errors[k.Id]=e.Message;}
        }
        _packs=packs;_keywords=keywords;Errors=errors;
        EditedCardIds=cards.Where(c=>c.SourceCardId.Length>0).Select(c=>c.SourceCardId).ToHashSet(StringComparer.Ordinal);
        AuthoredPacks=packs.Where(p=>!p.IsBuiltIn).Select(p=>new PackDescriptor(p.Id,p.Name,p.IsExpansion?p.BasePackId:null,cards.Count(c=>c.PackId==p.Id))).ToArray();
        DeckCardPacks.ConfigureAuthored(cards.Where(c=>c.PackId.Length>0).ToDictionary(c=>c.RuntimeId,c=>c.PackId),packs.Where(p=>p.IsExpansion).ToDictionary(p=>p.Id,p=>p.BasePackId!));
        ConstructionRules.ConfigureCustomNations(Nations.Select(n=>n.Id).Concat(OrcEngineHost.NativeNations.Select(n=>n.Id)));
    }
    public static string? CheckScope(DiyCardDraft draft)
    {
        if(draft.PackId.Length==0)return null;
        var pack=_packs.FirstOrDefault(p=>p.Id==draft.PackId);if(pack is null)return "卡牌所属卡包不存在";
        var vocabulary=_packs.Where(p=>p.Id==pack.Id||p.Id==pack.BasePackId).ToArray();
        if(draft.Nation.StartsWith("nation-",StringComparison.Ordinal)&&!vocabulary.SelectMany(p=>p.Nations).Any(n=>n.Id==draft.Nation))return "此国家不属于当前卡包或基础卡包";
        if(draft.Keywords.Any(k=>k.StartsWith("kw-",StringComparison.Ordinal)&&!vocabulary.SelectMany(p=>p.Keywords).Any(v=>v.Id==k)))return "词条不属于当前卡包或基础卡包";
        return null;
    }
    public static IReadOnlyList<UiDiyChoice> NationsFor(string packId)=>DiyCardCompiler.BuiltInNations.Concat(_packs.Where(p=>p.Id==packId||_packs.Any(e=>e.Id==packId&&e.BasePackId==p.Id)).SelectMany(p=>p.Nations).Select(n=>new UiDiyChoice(n.Id,n.Name))).ToArray();
    public static IReadOnlyList<UiDiyChoice> KeywordsFor(string packId)=>_packs.Where(p=>p.Id==packId||_packs.Any(e=>e.Id==packId&&e.BasePackId==p.Id)).SelectMany(p=>p.Keywords).Select(k=>new UiDiyChoice(k.Id,k.Name)).ToArray();
    public static string[] KeywordGraphs(DiyCardDraft draft)=>_packs.SelectMany(p=>p.Keywords)
        // A native program is authoritative. Its description and retained legacy editor fields
        // must never register another pre-play selector alongside that program.
        .Where(k=>draft.Keywords.Contains(k.Id)&&k.ProgramJson is null).SelectMany(k=>k.Effects.Length>0
        ?k.Effects.Where(e=>e.DesktopJson is not null).Select(e=>e.DesktopJson!)
        :OrcInspector.CompileText(k.Id,k.EffectText,"unit").Parse.Effects.Where(e=>e.DesktopJson is not null).Select(e=>e.DesktopJson!)).ToArray();
}
