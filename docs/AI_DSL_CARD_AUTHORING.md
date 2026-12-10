# AI 造卡手册 · Handler DSL 单页版

> 面向：让 AI（经工具或手工）在本项目里**写一张能进对局的卡**。
> 目标：一份自足、可复核的最小路径——不读引擎源码也能写对 DSL，写完能落盘、能验证。
> 基线：引擎 `hitman-OLD6/OrC-KSD` v4（含 `7655007`），前端 `OrC-KSD.Godot` 2.0.0-rc.2+。
> 更新时间：2026-12-10。事实源冲突时以 `contracts/handler-dsl/v1/SPEC.md` 与代码为准。

---

## 0. 三条不许搞混的事实

1. **Handler DSL 不是旧版效果 DSL，也不是卡面文本 DSL。** 它的文档是 `handler-dsl/<name>.hdsl.json`，树结构，`schemaVersion: 1`。旧 `*.prefab.json`、卡面中文句式、桌面 JS 词表是另一套东西；DSL 里写旧 op 名会得到 `node-unknown`，不会自动翻译。
2. **一张可装载的卡 = 两份文件**：`cards/<id>.card.json`（我是谁）＋ `effects-v4/<id>.component.json`（我做什么）。卡在 `components.effects.prefabs[]` 里用**包内局部 id** 指向组件。
3. **DSL 不是资产**：`handler-dsl/*.hdsl.json` 没有 id、不进 lock、不 bump 版本，`AssetEditor.Commit` 提交即刻成功。资产是草案和摊平后的组件；只写 DSL 等于什么都没发生。

---

## 1. 写卡的最短闭环（照抄顺序）

```text
① 写 DSL 文档      editor.asset_commit("handler-dsl/x.hdsl.json", <JSON>)
② 写草案           editor.asset_commit("modings/x.draft.moding.json", <JSON>)
                   草案 asset.extends 指向模板，成员用 handler.dsl 引用 ①
③ 摊平             ModingFlattener.FlattenAndWrite → effects-v4/<id>.component.json
                   csx 由 DSL 现场生成，带 generated 标记（双哈希 + 行号映射）
④ 改卡引用         把 cards/*.card.json 的 components.effects.prefabs[] 指向 ③ 的产物 id
⑤ 转正             editor.promote → 下一局 match.start 生效
```

前端界面把这个闭环封装成“保存到卡包”：文本视图 →「应用到积木」→「保存到卡包」→ 返回卡牌 →「应用修改」。对应源码：`HandlerDslAuthoring.CommitDsl / CommitDraft / Flatten / RetargetReferences`、`HandlerBlockEditorScreen.ApplyCode / OpenSaveDialog`。

**当前对局不受影响**，`promote` 后下一局生效；没有对局内热替换，`editor.reload` 只算计划不落地。

---

## 2. DSL 文档语法（v1 封闭集）

### 2.1 文档骨架

```jsonc
{
  "schemaVersion": 1,          // 硬门，必须 1
  "catalogRevision": 0,        // 可选，仅诊断，永不作为拒绝理由
  "actions": [ /* 节点数组，顺序即执行顺序；可空但空 handler 无行为 */ ]
}
```

字段封闭：`additionalProperties: false`，出现表外字段直接拒绝。深度上限 64，整棵树，无 id、无 ref、无跳转边。

### 2.2 十个内建 op

| 类别 | 写法 | 硬约束 |
| --- | --- | --- |
| 控制流 | `{"op":"sequence","actions":[...]}` | actions 必填（可空） |
| | `{"op":"branch","test":<bool>,"then":[...],"else":[...]?}` | test→boolean；then 必填**非空**；没有 else 就**省略字段**，`"else":[]` 判 `graph-shape` |
| | `{"op":"loop","times":<number>,"actions":[...]}` | times 必填且推导为 number，否则 `loop-unbounded` |
| | `{"op":"while","test":<bool>,"limit":<number>,"actions":[...]}` | limit 只在开始时求值一次；缺/非 number = `loop-unbounded` |
| | `{"op":"iterate","over":<list<T>>,"as":"t","actions":[...]}` | over 必须是 list；循环体内禁止 `ask`/`choice`（`ask-in-loop`） |
| | `{"op":"choice","prompt":"...","options":[{"label":"...","actions":[...]}]}` | 玩家交互，选项非空、label 非空且不重复；各臂互斥不叠加 |
| 核心 | `{"op":"let","name":"x","value":<expr>}` | 建立绑定；`iterate` 用 `as`，两名字段不同但作用域规则相同 |
| | `{"op":"write","field":"Defense","value":<expr>}` | field 必须是**字符串字面量**，目标须在视图里声明且 writable |
| | `{"op":"ask","kind":"unit"|"hq"|"card","prompt":"...","bind":"x"?,"fallback":"empty"|"first"}` | 交互选靶；与纯查询 `unitsOf` 分离 |
| | `{"op":"script","inputs":[...],"outputs":[...],"body":"<csx>"}` | 逃生舱。**v1 的 inputs/outputs 只是声明，没有值通道**；正文只能用 `view`/`orcSelf`/`ctx`/`ct` 和前面已建立的绑定 |

动作节点形如 `{"op":"buff","target":{"var":"t"},"attack":{"lit":2},"defense":{"lit":2},"bind":"r"}`。合法 op 名取目录（`contracts/handler-dsl/v1/catalog.snapshot.json` 的 `nodes[].name`，当前 30 个，如 `damage`/`buff`/`draw`/`kill`/`pin`/`grant`/`revoke`/`unitsOf` 等）；未登记的名字 = `node-unknown`。

### 2.3 表达式：五种变体，恰好一个键

```jsonc
{"lit": 2}                                  // number/string/boolean 字面量
{"var": "drawn"}                            // 作用域内绑定
{"view": "Defense"}                         // 当前帧视图字段（须在成员 view 里声明）
{"read": {"of": "self", "path": "attack"}}  // 读宿主卡；of 也可为 {"var":"t"} 读被遍历实体
{"op": "sub", "args": [{"view":"Defense"},{"lit":1}]}
```

算子封闭集（17 个）：`add sub mul eq ne lt le gt ge and or not count sum max min empty`。**没有除法、取模、幂**。聚合只吃 `list<T>`；`sum`/`max`/`min` 只吃 `list<number>`。

引脚类型只有 `entity / number / string / boolean / list<T>`；没有结构体、字典、可空类型、`Player`/`Position`/`Deck` 一等类型。

### 2.4 真实例子（照抄通过向量的写法）

```json
{
  "schemaVersion": 1,
  "actions": [
    {
      "op": "damage",
      "target": { "view": "Target" },
      "amount": { "op": "sub", "args": [ { "view": "Defense" }, { "lit": 1 } ] }
    }
  ]
}
```

来源：`contracts/handler-dsl/v1/vectors/gen/001-literal-shift.gen.json`（通过向量）。
关键：**`entity` 引脚吃视图字段表达式**（如 `{"view":"Target"}`），不吃 `"self"` 字符串——`entity` 与 `string` 是不同类型，写错就是 `pin-type`。要做“给自己 +2+2”，`buff` 的 `target` 同样应取成员 view 中声明的实体字段（如 `Unit`），并按目录 `buff` 节点补齐 `attack`/`defense` 两个必填 number 引脚。触发时机（`unit.deployed`）写在模板/组件成员的 `mounts` 里，DSL 内不写。

---

## 3. 失败码 → 下一步（13 个，封闭）

| 码 | 常见原因 | 怎么修 |
| --- | --- | --- |
| `graph-shape` | 子节点非数组、深度>64、`else:[]`、`then` 缺失/空 | 删掉空 else 字段；检查数组层级 |
| `node-unknown` | op 不在内建∪目录、用了旧词表 op 名 | 查 `catalog.snapshot.json` 的 `nodes[].name` |
| `pin-unknown` | 表外字段、未声明引脚、未知 `view` 字段、`read.path` 不在可读项、表达式多键 | 对照目录引脚与成员 view 声明 |
| `pin-missing` | 必填引脚缺失 | 补齐，见目录 `inputs[].required` |
| `pin-type` | 类型不符（entity 接 number 等） | 按 §6 封闭集改表达式 |
| `bind-scope` | 绑定名非法/重名/遮蔽/跨作用域、未定义 `var` | 检查 `let`/`iterate.as`/`bind` 的作用域 |
| `write-forbidden` | `write` 目标未声明或 `writable:false` | 换可写字段，或改用动作节点 |
| `loop-unbounded` | 循环缺 `times`/`limit` 或类型错 | 补 number 上限 |
| `ask-in-loop` | `iterate` 体内有 `ask`/`choice` | 把交互移到循环外，改用 `unitsOf` 纯查询 |
| `schema-version` | `schemaVersion` ≠ 1 | 改成 1 |
| `expr-op-unknown` | 用了 `div`/`mod` 等 | 换封闭集内算子 |
| `expr-arity` | 算子参数个数错 | 按 §5 元数 |
| `expr-type` | 算子入参类型错、聚合输入非集合 | 按 §5 类型 |

节点路径定位：根 `$`，子节点 `actions[i]`、`actions[i].then[j]`、`actions[i].options[k].actions[j]`，字段级错误追加 `.字段名`，表达式内部追加 `.args[i]`。**DSL 没有节点 id，路径就是唯一坐标。**

---

## 4. 经 MCP 给 AI 的权威工具序列

服务器（单实例 sandbox）：

```bash
Orc.Server --mode sandbox --allow-debug-writes \
  --sandbox <work>/sandbox --packs <work>/sandbox/packs/<pack-id>
```

就绪标志＝stdout 首行 JSON `{"ready":true,"port":...}`。agent 以 `debug` 角色接入（`session.attach`）。

```text
editor.session_begin(mode=create|edit, packageId=..., dependsOnPackages=[...])
→ editor.asset_commit(path="cards/x.card.json", content=<完整卡 JSON>)
→ editor.asset_commit(path="effects-v4/x.component.json", content=<完整组件 JSON>)   // 手写权威通路
   或 editor.template_list → editor.template_get → editor.named_instantiate → editor.named_save
→ editor.promote
→ pool.register(directory=<新包目录>)     // 仅新建包；已有包不必重复
→ match.start（下一局生效）
```

全部写路径必须在 `--sandbox` 根内，否则 `path-denied`。`editor.asset_commit` 允许的扩展名：`*.card.json`／`*.component.json`／`*.prefab.json`／`*.deck.json`／`*.moding.json`／`*.hdsl.json`。组件提交时会做结构→csx 预编译→真实挂载门的整目录校验，失败**零残留**。

常见工具失败码：`not-ready`（缺会话/对局）、`invalid-arguments`、`path-denied`、`validation-failed`（细看 `details.editorCode`）、`missing-assets`、`not-supported`、`engine-rejected`。

`assets.pull` 前端已停用（v4 迁移后联机不传包），**别把它当交付通道**；双方各自装同一份包，`pool.register` 只影响服务器那一侧的包集合。

---

## 5. 本机路径与验证命令

| 东西 | 路径 |
| --- | --- |
| DSL 契约（语法/错误码/向量） | `H:\Working Folder\OrC-KSD-github\contracts\handler-dsl\v1\` |
| DSL 目录快照 | 同上 `catalog.snapshot.json` |
| 卡牌 DIY 全文档（v4） | 同上 `docs\卡牌DIY开发文档\README.md`（00–09 + 9 示例 + 3 参考表） |
| MCP 创作工作流 | 同上 `docs\MCP创作工作流\README.md` |
| 前端 DSL 保存实现 | `proto\bridge\Kards.Ui.OrcBridge\HandlerDsl\HandlerDslAuthoring.cs` |
| 文本视图 UI | `proto\ui\screens\HandlerBlockEditorScreen.cs` |
| 前端 DSL 验证向量 | `docs\design\HANDLER_DSL_VECTORS_20261105.md`、`HANDLER_DSL_REPLACE_20261103.md` |

```powershell
# 契约/保存链路回归（本机 2026-12-10：128/128 通过）
cd "H:\Working Folder\OrC-KSD.Godot"
dotnet test tests/Kards.Ui.Tests.csproj --filter "FullyQualifiedName~HandlerDsl|FullyQualifiedName~NativeWorkshop"

# 引擎侧 DSL 契约测试
cd "H:\Working Folder\OrC-KSD-github"
dotnet test tests/Orc.HandlerDsl.Tests/Orc.HandlerDsl.Tests.csproj
```

---

## 6. 已知边界（别把“能保存”当成“全平台能触发”）

- **文本视图 ≠ 原始 JSON 编辑器**：UI 里编辑的是 DSL 的文本投影（伪代码），点「应用到积木」才写回文档；触发时机由画布帽子/模板决定，DSL 里不写。
- **`script` 节点是逃生舱**：v1 没有输入输出值通道，复杂脚本优先走模板/组件手写。
- **外部桌面服务端的 program 词条效果已能触发**（2026-12-10 修）：客户端把 program 写进服务端认的 `keywords.json`，引擎 `McpService.CreateMatchAsync` 建局前注册 `ProgramKeywordComponent`，部署 +2+2 真实生效（联机用例 4/5 通过）。
- **中文文本词条也走 program（2026-12-10 修）**：没有 ProgramJson 的词条由 `TextKeywordProgram` 把前端结构化图（`changeAttribute`/`draw`/`damage` 等可安全映射的 op）转成引擎原生 program，与显式 program 共用注册链，外部/内嵌服务端都能触发。不可映射的 op 保持旧 snapshots 路径（不会半截生效）。
- **模板库根**：引擎缺省推导 `packs/effect-templates`；缺失时 `template.*` 回 `template-root-missing`，手写组件路径不受影响。

---

## 7. 交付前自检（AI 必答）

1. `schemaVersion` 是 1？所有字段都在封闭集内？
2. 每个 `op` 都在目录里？每个引脚名/类型都对得上 `catalog.snapshot.json`？
3. 循环都有 `times`/`limit`？`iterate` 体内没有 `ask`/`choice`？
4. `var` 都在作用域内？`read.path` 都在可读项里？
5. 触发时机写在 `mounts`/模板里，不是 DSL 里？
6. DSL、草案、摊平产物、卡引用四件都落盘了？只写 DSL 不算做卡。
7. 跑过 §5 的验证命令，并把输出贴回来？
